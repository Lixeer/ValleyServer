using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;

namespace HeadlessServer.Cli.Tui
{
    /// <summary>
    /// Full-screen operator dashboard for the dedicated server: status header, live player
    /// list, log tail and a command line.
    ///
    /// The simulation thread only publishes immutable <see cref="TuiData.Snapshot"/> values.
    /// This class reads those snapshots and queues command lines through
    /// <see cref="ConsoleCommandReader"/>, so the UI never touches game or network state.
    /// </summary>
    internal static class TuiApp
    {
        private const string Reverse = "\u001b[7m";
        private const int MaxLogLines = 1200;
        private const int MaxHistory = 100;
        private const int RefreshMs = 80;

        private enum Focus
        {
            Input,
            Players,
            Logs
        }

        private enum Page
        {
            Dashboard,
            Logs,
            Plugins,
            Settings,
            Saves
        }

        private enum Overlay
        {
            None,
            Help,
            Actions
        }

        private sealed class LogLine
        {
            public LogLevel Level { get; init; }
            public string Text { get; init; } = "";
        }

        private sealed class Sink : IConsoleSink
        {
            public void WriteLine(string text) => AddRawLine(text);
        }

        private static readonly object renderSync = new object();
        private static readonly object logSync = new object();
        private static readonly TuiScreen screen = new TuiScreen();
        private static readonly TuiInputReader input = new TuiInputReader();
        private static readonly List<LogLine> logLines = new List<LogLine>();
        private static readonly List<string> history = new List<string>();
        private static readonly StringBuilder buffer = new StringBuilder();

        private static IReadOnlyList<string> commandNames = Array.Empty<string>();
        private static Thread? renderThread;
        private static volatile bool running;
        private static volatile TuiData.Snapshot snapshot = TuiData.Snapshot.Empty;

        private static Focus focus = Focus.Input;
        private static Page page = Page.Dashboard;
        private static Overlay overlay = Overlay.None;
        private static int selectedPlayer;
        private static int logScroll;
        private static int logFilter = (int)LogLevel.Info;
        private static int actionIndex;
        private static int cursor;
        private static int historyIndex = -1;
        private static string historyDraft = "";
        private static string status = "";
        private static long statusUntilMs;
        private static long lastSnapshotMs;
        private static string completionPrefix = "";
        private static string completionChoice = "";
        private static int completionIndex;

        public static bool IsActive { get; private set; }

        // ---------------------------------------------------------------- lifecycle

        /// <summary>
        /// Starts the dashboard when the terminal can host it. <c>--no-tui</c> always wins,
        /// <c>--tui</c> forces it; otherwise an interactive colour terminal is required.
        /// </summary>
        public static bool TryStart(string[] args, IEnumerable<string> commands)
        {
            if (HasFlag(args, "--no-tui"))
                return false;

            bool forced = HasFlag(args, "--tui");
            if (!forced && (!Terminal.IsInteractive || !Terminal.UseColor || Console.IsInputRedirected))
                return false;

            commandNames = commands.Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            try
            {
                Start();
                return true;
            }
            catch (Exception ex)
            {
                Abort();
                Log.Warn("TUI", $"Could not start the dashboard ({ex.Message}); falling back to plain logs.");
                return false;
            }
        }

        private static void Start()
        {
            TuiData.StartedAtMs = Environment.TickCount64;
            Terminal.Sink = new Sink();
            Log.EntryWritten += OnLogEntry;
            screen.Enter();
            input.Start();

            running = true;
            renderThread = new Thread(RenderLoop)
            {
                IsBackground = true,
                Name = "TUI"
            };
            renderThread.Start();
            IsActive = true;

            Log.Info("TUI", "Dashboard started. F1 help, F2 plugins, F3 settings, F5 saves, F6 console.");
        }

        private static void Abort()
        {
            running = false;
            try { input.Stop(); } catch { }
            try
            {
                lock (renderSync)
                    screen.Exit();
            }
            catch { }
            Log.EntryWritten -= OnLogEntry;
            Terminal.Sink = null;
            IsActive = false;
        }

        /// <summary>Restores the plain console and prints the last log lines.</summary>
        public static void Stop()
        {
            if (!IsActive && !running)
                return;

            running = false;
            IsActive = false;

            try { input.Stop(); } catch { }
            lock (renderSync)
            {
                try { screen.Exit(); } catch { }
            }

            Log.EntryWritten -= OnLogEntry;
            Terminal.Sink = null;

            List<string> tail = SnapshotLogs();
            int start = Math.Max(0, tail.Count - 20);
            for (int i = start; i < tail.Count; i++)
                Terminal.WriteLine(tail[i]);
        }

        /// <summary>Publishes a new snapshot. Called on the simulation thread at ~5 Hz.</summary>
        public static void Tick(HeadlessGameServer server)
        {
            if (!IsActive)
                return;

            long now = Environment.TickCount64;
            if (now - lastSnapshotMs < 200)
                return;

            lastSnapshotMs = now;
            try
            {
                snapshot = TuiData.Capture(server);
            }
            catch (Exception ex)
            {
                SetStatus($"状态刷新失败：{ex.Message}");
            }
        }

        // ---------------------------------------------------------------- logs

        private static void OnLogEntry(LogEntryEventArgs entry)
        {
            AddLog(new LogLine { Level = entry.Level, Text = entry.Text });
        }

        private static void AddRawLine(string text)
        {
            if (string.IsNullOrEmpty(text))
                return;

            AddLog(new LogLine { Level = LogLevel.Info, Text = text });
        }

        private static void AddLog(LogLine line)
        {
            lock (logSync)
            {
                logLines.Add(line);
                if (logLines.Count > MaxLogLines)
                    logLines.RemoveRange(0, logLines.Count - MaxLogLines);
            }
        }

        private static bool PassesFilter(LogLine line)
        {
            // "Info" means Info and above; "Trace" means everything.
            return (int)line.Level >= logFilter;
        }

        private static List<string> SnapshotLogs()
        {
            var result = new List<string>();
            lock (logSync)
            {
                foreach (LogLine line in logLines)
                {
                    if (!PassesFilter(line))
                        continue;

                    string[] parts = line.Text.Replace("\r", "").Split('\n');
                    foreach (string part in parts)
                        result.Add(part);
                }
            }
            return result;
        }

        private static string FilterName() => ((LogLevel)logFilter) switch
        {
            LogLevel.Trace => "全部",
            LogLevel.Debug => "调试+",
            LogLevel.Info => "信息+",
            LogLevel.Warn => "警告+",
            LogLevel.Error => "错误",
            _ => "信息+"
        };

        private static void CycleLogFilter()
        {
            int[] order =
            {
                (int)LogLevel.Info,
                (int)LogLevel.Warn,
                (int)LogLevel.Error,
                (int)LogLevel.Debug,
                (int)LogLevel.Trace
            };
            int index = Array.IndexOf(order, logFilter);
            logFilter = order[(index + 1 + order.Length) % order.Length];
            logScroll = 0;
            SetStatus($"日志级别：{FilterName()}");
        }

        // ---------------------------------------------------------------- render loop

        private static void RenderLoop()
        {
            while (running)
            {
                while (running && input.TryRead(out TuiInputEvent ev))
                    HandleKey(ev);

                if (!running)
                    break;

                try
                {
                    lock (renderSync)
                        Render();
                }
                catch
                {
                    // A render failure must not kill the simulation; try again next frame.
                }

                Thread.Sleep(RefreshMs);
            }
        }

        private static void Render()
        {
            screen.Measure();
            int width = screen.Width;
            int height = screen.Height;
            var rows = new List<string>(height);

            rows.Add(Header(width));
            rows.Add(Style.Paint(new string('─', width), Style.Gray));

            int bodyHeight = Math.Max(1, height - 5);
            List<string> body;

            if (overlay == Overlay.Help)
                body = Box("帮助", HelpLines(), width, bodyHeight);
            else if (overlay == Overlay.Actions)
                body = BuildActions(width, bodyHeight);
            else
            {
                switch (page)
                {
                    case Page.Logs:
                        body = BuildLogsPage(width, bodyHeight);
                        break;
                    case Page.Plugins:
                        body = Box("插件管理", new[]
                        {
                            "敬请期待",
                            "",
                            "当前服务端版本尚未提供插件系统。",
                            "此页面会在后续版本开放。"
                        }, width, bodyHeight);
                        break;
                    case Page.Settings:
                        body = Box("服务器设置", new[]
                        {
                            "敬请期待",
                            "",
                            "当前版本请直接编辑 config.json，然后重启服务器。",
                            "TUI 内编辑配置会在后续版本开放。"
                        }, width, bodyHeight);
                        break;
                    case Page.Saves:
                        body = Box("存档管理", new[]
                        {
                            "敬请期待",
                            "",
                            "当前版本请使用控制台命令 saves 和 save。",
                            "TUI 内切换存档会在后续版本开放。"
                        }, width, bodyHeight);
                        break;
                    default:
                        body = BuildDashboard(width, bodyHeight);
                        break;
                }
            }

            rows.AddRange(body);
            rows.Add(StatusLine(width));
            rows.Add(InputLine(width));
            rows.Add(HintLine(width));

            bool showCursor = page == Page.Dashboard && overlay == Overlay.None && focus == Focus.Input;
            int cursorRow = Math.Max(0, height - 2);
            int cursorColumn = 2 + Style.VisibleWidth(buffer.ToString(0, Math.Min(cursor, buffer.Length)));

            screen.Render(rows, cursorRow, cursorColumn, showCursor);
        }

        private static string Header(int width)
        {
            TuiData.Snapshot current = snapshot;
            string left = Style.Paint(" ValleyServer ", Style.Bold, Style.BrightWhite)
                          + Style.Paint("v3.1.1-valley", Style.Gray);

            string right = $"在线 {current.Online}/{current.MaxPlayers}   {current.Calendar}   {current.Weather}   运行 {current.Uptime}";
            if (current.Festival && !string.IsNullOrEmpty(current.FestivalName))
                right += $"   节日：{current.FestivalName}";

            int gap = Math.Max(1, width - Style.VisibleWidth(left) - Style.VisibleWidth(right));
            return TuiText.Fit(left + new string(' ', gap) + Style.Paint(right, Style.Gray), width);
        }

        private static List<string> BuildDashboard(int width, int height)
        {
            int leftWidth = Math.Clamp(width * 42 / 100, 28, Math.Max(28, width - 26));
            int rightWidth = Math.Max(10, width - leftWidth - 1);

            List<string> left = BuildPlayers(leftWidth, height);
            List<string> right = BuildLogTail(rightWidth, height);
            var rows = new List<string>(height);

            for (int i = 0; i < height; i++)
            {
                string l = i < left.Count ? left[i] : "";
                string r = i < right.Count ? right[i] : "";
                rows.Add(TuiText.Fit(l, leftWidth) + Style.Paint("│", Style.Gray) + TuiText.Fit(r, rightWidth));
            }
            return rows;
        }

        private static List<string> BuildPlayers(int width, int height)
        {
            TuiData.Snapshot current = snapshot;
            var rows = new List<string>
            {
                Style.Paint($"玩家 ({current.Players.Count})", Style.Bold, Style.Cyan)
            };

            int listRows = Math.Max(1, height - 3);
            if (current.Players.Count == 0)
            {
                rows.Add(Style.Paint("  暂无在线玩家", Style.Gray));
            }
            else
            {
                selectedPlayer = Math.Clamp(selectedPlayer, 0, current.Players.Count - 1);
                int start = Math.Max(0, Math.Min(selectedPlayer - listRows / 2, current.Players.Count - listRows));

                for (int i = start; i < current.Players.Count && rows.Count <= listRows; i++)
                {
                    TuiData.PlayerRow player = current.Players[i];
                    string location = player.Location;
                    string line = TuiText.Fit($"  {player.Name}", Math.Max(8, width - Style.VisibleWidth(location) - 1)) + location;
                    rows.Add(i == selectedPlayer && focus == Focus.Players
                        ? Style.Paint(line, Reverse)
                        : line);
                }
            }

            while (rows.Count < height - 1)
                rows.Add("");

            string hint;
            if (current.Players.Count > 0 && selectedPlayer < current.Players.Count)
            {
                TuiData.PlayerRow player = current.Players[selectedPlayer];
                hint = $"{(focus == Focus.Players ? "▸ " : "  ")}{player.Name} @ {player.Location} ({player.TileX},{player.TileY})";
            }
            else
            {
                hint = "  等待玩家加入";
            }

            rows.Add(TuiText.Fit(Style.Paint(hint, Style.Gray), width));
            return rows;
        }

        private static List<string> BuildLogTail(int width, int height)
        {
            var rows = new List<string>
            {
                Style.Paint($"日志 · {FilterName()}", Style.Bold, Style.Cyan)
            };

            List<string> logs = SnapshotLogs();
            int available = Math.Max(0, height - 1);
            int start = Math.Max(0, logs.Count - available);

            for (int i = 0; i < available - (logs.Count - start); i++)
                rows.Add("");

            for (int i = start; i < logs.Count; i++)
                rows.Add(TuiText.Truncate(logs[i], width));

            while (rows.Count < height)
                rows.Add("");

            return rows;
        }

        private static List<string> BuildLogsPage(int width, int height)
        {
            List<string> logs = SnapshotLogs();
            int available = Math.Max(1, height - 2);
            int maxScroll = Math.Max(0, logs.Count - available);
            logScroll = Math.Clamp(logScroll, 0, maxScroll);

            int end = Math.Max(0, logs.Count - logScroll);
            int start = Math.Max(0, end - available);

            var rows = new List<string>
            {
                Style.Paint($"日志 · {FilterName()} · {logs.Count} 条", Style.Bold, Style.Cyan)
            };

            for (int i = start; i < end; i++)
                rows.Add(TuiText.Truncate(logs[i], width));

            while (rows.Count < height)
                rows.Add("");

            return rows;
        }

        private static List<string> BuildActions(int width, int height)
        {
            TuiData.Snapshot current = snapshot;
            string name = current.Players.Count > 0 && selectedPlayer < current.Players.Count
                ? current.Players[selectedPlayer].Name
                : "未选择玩家";

            string[] actions =
            {
                "踢出玩家            敬请期待",
                "给予物品            敬请期待",
                "传送到指定位置      敬请期待",
                "查看玩家详情        敬请期待"
            };

            var lines = new List<string>
            {
                $"玩家操作 · {name}",
                "",
            };

            for (int i = 0; i < actions.Length; i++)
                lines.Add(i == actionIndex ? Style.Paint("› " + actions[i], Reverse) : "  " + actions[i]);

            lines.Add("");
            lines.Add("Esc 返回");
            return Box("玩家操作", lines, width, height);
        }

        private static IEnumerable<string> HelpLines()
        {
            yield return "F1 帮助    F2 插件    F3 设置    F4 切换焦点    F5 存档    F6 控制台";
            yield return "Tab 补全    ↑↓ 选择/历史    Enter 执行/操作";
            yield return "PgUp/PgDn 滚动日志    F 切换日志级别    Esc 关闭/返回";
            yield return "Ctrl+C 停止服务器";
            yield return "";
            yield return "插件、设置、存档和玩家操作在当前服务端版本中显示为“敬请期待”。";
        }

        private static List<string> Box(string title, IEnumerable<string> lines, int width, int height)
        {
            int boxWidth = Math.Min(Math.Max(30, width - 8), 72);
            int inner = boxWidth - 2;
            var box = new List<string>
            {
                "┌" + new string('─', inner) + "┐",
                "│" + TuiText.Fit(" " + title, inner) + "│",
                "│" + TuiText.Fit("", inner) + "│"
            };

            foreach (string line in lines)
                box.Add("│" + TuiText.Fit(" " + line, inner) + "│");

            box.Add("└" + new string('─', inner) + "┘");

            var rows = new List<string>(height);
            int top = Math.Max(0, (height - box.Count) / 2);
            for (int i = 0; i < top; i++)
                rows.Add("");

            int left = Math.Max(0, (width - boxWidth) / 2);
            foreach (string line in box)
            {
                if (rows.Count >= height)
                    break;
                rows.Add(TuiText.Fit(new string(' ', left) + line, width));
            }

            while (rows.Count < height)
                rows.Add("");

            return rows;
        }

        private static string StatusLine(int width)
        {
            string text = Environment.TickCount64 < statusUntilMs && status.Length > 0
                ? status
                : DefaultHint();
            return TuiText.Fit(" " + text, width);
        }

        private static string DefaultHint()
        {
            if (overlay == Overlay.Help)
                return "Esc 关闭帮助";
            if (overlay == Overlay.Actions)
                return "↑↓ 选择 · Enter 确认 · Esc 返回";

            return page switch
            {
                Page.Logs => "↑↓ 滚动 · PgUp/PgDn 翻页 · F 切换级别 · Esc 返回",
                Page.Plugins or Page.Settings or Page.Saves => "Esc 返回",
                _ => "F4 切换焦点 · Tab 补全 · ↑↓ 选择/历史 · Enter 执行/操作 · F1 帮助 · F6 控制台"
            };
        }

        private static string InputLine(int width)
        {
            string prompt = Style.Paint("> ", Style.Bold, Style.Cyan);
            string content = buffer.Length == 0
                ? Style.Paint("输入命令，Enter 执行", Style.Gray)
                : buffer.ToString();
            return TuiText.Fit(prompt + content, width);
        }

        private static string HintLine(int width)
        {
            string hint = page == Page.Dashboard
                ? " F1 帮助   F2 插件   F3 设置   F4 焦点   F5 存档   F6 控制台   Ctrl+C 停止"
                : " Esc 返回   F1 帮助   F6 控制台";
            return TuiText.Fit(Style.Paint(hint, Style.Gray), width);
        }

        // ---------------------------------------------------------------- input

        private static void HandleKey(TuiInputEvent ev)
        {
            if (ev.Key == TuiKey.Function)
            {
                switch (ev.FunctionNumber)
                {
                    case 1:
                        overlay = overlay == Overlay.Help ? Overlay.None : Overlay.Help;
                        return;
                    case 2:
                        page = page == Page.Plugins ? Page.Dashboard : Page.Plugins;
                        overlay = Overlay.None;
                        return;
                    case 3:
                        page = page == Page.Settings ? Page.Dashboard : Page.Settings;
                        overlay = Overlay.None;
                        return;
                    case 4:
                        CycleFocus();
                        return;
                    case 5:
                        page = page == Page.Saves ? Page.Dashboard : Page.Saves;
                        overlay = Overlay.None;
                        return;
                    case 6:
                        ExitToConsole();
                        return;
                }
            }

            if (ev.Key == TuiKey.Escape)
            {
                if (overlay != Overlay.None)
                {
                    overlay = Overlay.None;
                    return;
                }
                if (page != Page.Dashboard)
                {
                    page = Page.Dashboard;
                    return;
                }
                if (focus != Focus.Input)
                {
                    focus = Focus.Input;
                    return;
                }
                buffer.Clear();
                cursor = 0;
                ResetCompletion();
                return;
            }

            if (ev.Key == TuiKey.Tab)
            {
                if (overlay == Overlay.None && page == Page.Dashboard && focus == Focus.Input)
                    CompleteInput();
                else
                    CycleFocus();
                return;
            }

            if (ev.Key == TuiKey.Enter)
            {
                if (overlay == Overlay.Actions)
                {
                    SetStatus("该功能尚未在服务端实现（敬请期待）。");
                    overlay = Overlay.None;
                    return;
                }
                if (overlay == Overlay.Help)
                {
                    overlay = Overlay.None;
                    return;
                }
                if (page != Page.Dashboard)
                {
                    page = Page.Dashboard;
                    return;
                }
                if (focus == Focus.Players)
                {
                    overlay = Overlay.Actions;
                    actionIndex = 0;
                    return;
                }
                Submit();
                return;
            }

            if (ev.Key == TuiKey.Up || ev.Key == TuiKey.Down)
            {
                int direction = ev.Key == TuiKey.Up ? -1 : 1;
                if (overlay == Overlay.Actions)
                {
                    actionIndex = Math.Clamp(actionIndex + direction, 0, 3);
                    return;
                }
                if (page == Page.Logs)
                {
                    logScroll = Math.Max(0, logScroll - direction);
                    return;
                }
                if (page == Page.Dashboard && focus == Focus.Players)
                {
                    if (snapshot.Players.Count > 0)
                        selectedPlayer = Math.Clamp(selectedPlayer + direction, 0, snapshot.Players.Count - 1);
                    return;
                }
                if (page == Page.Dashboard && focus == Focus.Input)
                {
                    RecallHistory(direction);
                    return;
                }
                return;
            }

            if (ev.Key == TuiKey.PageUp || ev.Key == TuiKey.PageDown)
            {
                if (page == Page.Logs)
                {
                    int step = Math.Max(1, screen.Height / 2);
                    logScroll = ev.Key == TuiKey.PageUp
                        ? logScroll + step
                        : Math.Max(0, logScroll - step);
                }
                return;
            }

            if (ev.Key == TuiKey.Backspace)
            {
                if (page == Page.Dashboard && overlay == Overlay.None && focus == Focus.Input && cursor > 0)
                {
                    buffer.Remove(cursor - 1, 1);
                    cursor--;
                    ResetCompletion();
                }
                return;
            }

            if (ev.Key == TuiKey.Delete)
            {
                if (page == Page.Dashboard && overlay == Overlay.None && focus == Focus.Input && cursor < buffer.Length)
                {
                    buffer.Remove(cursor, 1);
                    ResetCompletion();
                }
                return;
            }

            if (ev.Key == TuiKey.Left)
            {
                if (focus == Focus.Input && cursor > 0)
                    cursor--;
                return;
            }

            if (ev.Key == TuiKey.Right)
            {
                if (focus == Focus.Input && cursor < buffer.Length)
                    cursor++;
                return;
            }

            if (ev.Key == TuiKey.Home)
            {
                if (focus == Focus.Input)
                    cursor = 0;
                return;
            }

            if (ev.Key == TuiKey.End)
            {
                if (focus == Focus.Input)
                    cursor = buffer.Length;
                return;
            }

            if (ev.Key == TuiKey.Control)
            {
                switch (char.ToUpperInvariant(ev.Character))
                {
                    case 'C':
                        Program.RequestGracefulShutdown("Ctrl+C");
                        return;
                    case 'U':
                        if (focus == Focus.Input)
                        {
                            buffer.Clear();
                            cursor = 0;
                            ResetCompletion();
                        }
                        return;
                    case 'W':
                        if (focus == Focus.Input)
                            DeleteLastWord();
                        return;
                }
                return;
            }

            if (ev.Key != TuiKey.Character)
                return;

            if (page == Page.Logs)
            {
                if (ev.Character == 'f' || ev.Character == 'F')
                    CycleLogFilter();
                return;
            }

            if (page != Page.Dashboard || overlay != Overlay.None)
                return;

            if (focus != Focus.Input)
            {
                if (ev.Character == 'i' || ev.Character == '/')
                    focus = Focus.Input;
                else if (ev.Character == 'l' || ev.Character == 'L')
                    page = Page.Logs;
                return;
            }

            if (!char.IsControl(ev.Character))
            {
                buffer.Insert(cursor, ev.Character);
                cursor++;
                ResetCompletion();
            }
        }

        private static void CycleFocus()
        {
            if (page != Page.Dashboard)
                return;

            focus = focus switch
            {
                Focus.Input => Focus.Players,
                Focus.Players => Focus.Logs,
                _ => Focus.Input
            };
        }

        private static void Submit()
        {
            string line = buffer.ToString().Trim();
            if (line.Length == 0)
                return;

            history.Add(line);
            if (history.Count > MaxHistory)
                history.RemoveRange(0, history.Count - MaxHistory);

            historyIndex = -1;
            historyDraft = "";
            buffer.Clear();
            cursor = 0;
            ResetCompletion();

            ConsoleCommandReader.Enqueue(line);
            SetStatus($"已提交：{line}");
        }

        private static void RecallHistory(int direction)
        {
            if (history.Count == 0)
                return;

            if (historyIndex == -1 && direction < 0)
            {
                historyDraft = buffer.ToString();
                historyIndex = history.Count - 1;
            }
            else
            {
                historyIndex += direction;
            }

            if (historyIndex < 0 || historyIndex >= history.Count)
            {
                historyIndex = -1;
                buffer.Clear().Append(historyDraft);
            }
            else
            {
                buffer.Clear().Append(history[historyIndex]);
            }

            cursor = buffer.Length;
            ResetCompletion();
        }

        private static void CompleteInput()
        {
            string text = buffer.ToString();
            string baseText = text == completionChoice && completionPrefix.Length > 0
                ? completionPrefix
                : text;

            if (baseText.Contains(' '))
                return;

            if (baseText != completionPrefix || text != completionChoice)
            {
                completionPrefix = baseText;
                completionIndex = 0;
            }

            string[] matches = commandNames
                .Where(name => name.StartsWith(baseText, StringComparison.OrdinalIgnoreCase))
                .ToArray();

            if (matches.Length == 0)
                return;

            string choice = matches[completionIndex % matches.Length];
            completionChoice = choice;
            buffer.Clear().Append(choice);
            cursor = buffer.Length;

            if (matches.Length > 1)
            {
                completionIndex = (completionIndex + 1) % matches.Length;
                SetStatus($"补全：{string.Join("  ", matches)}");
            }
        }

        private static void ResetCompletion()
        {
            completionPrefix = "";
            completionChoice = "";
            completionIndex = 0;
        }

        private static void DeleteLastWord()
        {
            if (cursor == 0)
                return;

            int index = cursor;
            while (index > 0 && char.IsWhiteSpace(buffer[index - 1]))
                index--;
            while (index > 0 && !char.IsWhiteSpace(buffer[index - 1]))
                index--;

            buffer.Remove(index, cursor - index);
            cursor = index;
            ResetCompletion();
        }

        private static void SetStatus(string text)
        {
            status = text;
            statusUntilMs = Environment.TickCount64 + 4000;
        }

        private static void ExitToConsole()
        {
            Stop();
            ConsoleCommandReader.Start(() => commandNames);
        }

        private static bool HasFlag(string[] args, string flag)
        {
            foreach (string arg in args)
            {
                if (string.Equals(arg, flag, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }
    }
}
