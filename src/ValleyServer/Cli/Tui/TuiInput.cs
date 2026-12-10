using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace HeadlessServer.Cli.Tui
{
    internal enum TuiKey
    {
        Character,
        Enter,
        Backspace,
        Tab,
        BackTab,
        Escape,
        Up,
        Down,
        Left,
        Right,
        Home,
        End,
        PageUp,
        PageDown,
        Delete,
        Insert,
        Control,
        Function,
        Mouse
    }

    /// <summary>One decoded key press, control chord or mouse event.</summary>
    internal readonly struct TuiInputEvent
    {
        public TuiKey Key { get; init; }
        public char Character { get; init; }
        public int FunctionNumber { get; init; }

        /// <summary>1-based terminal column for mouse events.</summary>
        public int MouseX { get; init; }

        /// <summary>1-based terminal row for mouse events.</summary>
        public int MouseY { get; init; }

        /// <summary>0 left, 1 middle, 2 right, 64 wheel up, 65 wheel down.</summary>
        public int MouseButton { get; init; }

        public bool MousePressed { get; init; }
    }

    /// <summary>
    /// Reads the terminal in raw mode and turns VT input sequences (arrows, function keys,
    /// SGR mouse reports) into <see cref="TuiInputEvent"/> values. The thread owns no game
    /// state: events are queued for the render thread, which applies them.
    /// </summary>
    internal sealed class TuiInputReader
    {
        private readonly ConcurrentQueue<TuiInputEvent> events = new();
        private Thread? thread;
        private volatile bool running;
        private volatile uint osThreadId;

        /// <summary>Private CONIN$ handle owned by the reader thread; closing it unblocks reads.</summary>
        private IntPtr readHandle = IntPtr.Zero;
        private IntPtr stdinHandle = IntPtr.Zero;
        private uint originalMode;
        private bool modeSaved;

        public void Start()
        {
            if (thread is { IsAlive: true })
                return;

            // A previous dashboard session may have left decoded keys behind.
            while (events.TryDequeue(out _))
            {
            }

            osThreadId = 0;
            running = true;
            EnterRawMode();

            thread = new Thread(() =>
            {
                osThreadId = GetCurrentThreadId();
                ReadLoop();
            })
            {
                IsBackground = true,
                Name = "TUI Input"
            };
            thread.Start();
        }

        public void Stop()
        {
            running = false;

            // Close our private console handle first: a pending ReadFile on it fails
            // immediately, so the reader thread always leaves and stops stealing keys.
            IntPtr handle = Interlocked.Exchange(ref readHandle, IntPtr.Zero);
            if (handle != IntPtr.Zero)
            {
                try { CloseHandle(handle); } catch { }
            }

            // Belt and braces for the (unlikely) case where the thread is parked elsewhere.
            if (OperatingSystem.IsWindows() && osThreadId != 0)
            {
                IntPtr threadHandle = IntPtr.Zero;
                try
                {
                    threadHandle = OpenThread(ThreadTerminateAccess, false, osThreadId);
                    if (threadHandle != IntPtr.Zero)
                        CancelSynchronousIo(threadHandle);
                }
                catch
                {
                }
                finally
                {
                    if (threadHandle != IntPtr.Zero)
                        CloseHandle(threadHandle);
                }
            }

            RestoreMode();
        }

        public bool TryRead(out TuiInputEvent value) => events.TryDequeue(out value);

        // ---------------------------------------------------------------- terminal modes

        private const int StdInputHandle = -10;
        private const uint EnableProcessedInput = 0x0001;
        private const uint EnableLineInput = 0x0002;
        private const uint EnableEchoInput = 0x0004;
        private const uint EnableWindowInput = 0x0008;
        private const uint EnableMouseInput = 0x0010;
        private const uint EnableQuickEditMode = 0x0040;
        private const uint EnableExtendedFlags = 0x0080;
        private const uint EnableVirtualTerminalInput = 0x0200;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetStdHandle(int nStdHandle);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetConsoleMode(IntPtr hConsoleHandle, out uint lpMode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetConsoleMode(IntPtr hConsoleHandle, uint dwMode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CancelSynchronousIo(IntPtr hThread);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenThread(uint dwDesiredAccess, bool bInheritHandle, uint dwThreadId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        /// <summary>THREAD_TERMINATE: required by <see cref="CancelSynchronousIo"/>.</summary>
        private const uint ThreadTerminateAccess = 0x0001;

        private const uint GenericRead = 0x80000000;
        private const uint GenericWrite = 0x40000000;
        private const uint FileShareRead = 0x00000001;
        private const uint FileShareWrite = 0x00000002;
        private const uint OpenExisting = 3;

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode,
            IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        private void EnterRawMode()
        {
            try
            {
                if (Console.IsInputRedirected)
                    return;

                Console.InputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            }
            catch
            {
                // Encoding changes are not critical; ASCII input still works.
            }

            try
            {
                Console.TreatControlCAsInput = true;
            }
            catch
            {
                // Falls back to the CancelKeyPress handler in Program.
            }

            if (!OperatingSystem.IsWindows())
                return;

            try
            {
                stdinHandle = GetStdHandle(StdInputHandle);
                if (stdinHandle == IntPtr.Zero || stdinHandle == new IntPtr(-1))
                    return;
                if (!GetConsoleMode(stdinHandle, out uint mode))
                    return;

                originalMode = mode;
                modeSaved = true;

                uint raw = mode;
                raw &= ~(EnableProcessedInput | EnableLineInput | EnableEchoInput | EnableQuickEditMode);
                raw |= EnableExtendedFlags | EnableWindowInput | EnableMouseInput | EnableVirtualTerminalInput;
                SetConsoleMode(stdinHandle, raw);
            }
            catch
            {
                modeSaved = false;
            }
        }

        private void RestoreMode()
        {
            try
            {
                // Hand Ctrl+C back to the process so the plain command line keeps its
                // graceful-shutdown shortcut after a live TUI -> CLI switch.
                Console.TreatControlCAsInput = false;
            }
            catch
            {
            }

            if (!modeSaved || stdinHandle == IntPtr.Zero)
                return;

            try
            {
                SetConsoleMode(stdinHandle, originalMode);
            }
            catch
            {
            }
            modeSaved = false;
        }

        // ---------------------------------------------------------------- decoding

        private void ReadLoop()
        {
            try
            {
                // Wrap the console handle without taking ownership: disposing (or finalizing) a
                // stream that owns it would close the console input handle and break both the
                // dashboard restarts and the plain command line that takes over after F6.
                Stream stream;
                if (OperatingSystem.IsWindows())
                {
                    // A private CONIN$ handle: closing it (in Stop) aborts the blocking read
                    // without touching the standard input handle the CLI reader uses.
                    IntPtr handle = CreateFileW("CONIN$", GenericRead | GenericWrite,
                        FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);

                    if (handle == IntPtr.Zero || handle == new IntPtr(-1))
                        handle = GetStdHandle(StdInputHandle);

                    readHandle = handle;
                    stream = new FileStream(new SafeFileHandle(handle, ownsHandle: false), FileAccess.Read, 4096);
                }
                else
                {
                    stream = Console.OpenStandardInput();
                }

                var reader = new StreamReader(stream, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, bufferSize: 4096);

                var parser = new Parser(events);
                while (running)
                {
                    int value = reader.Read();
                    if (value < 0)
                        break; // EOF: detached console, pipe closed.
                    parser.Feed((char)value);
                }
            }
            catch
            {
                // Console disappeared; nothing useful to report from a background reader.
            }
        }

        private sealed class Parser
        {
            private enum State
            {
                Ground,
                Escape,
                Csi,
                Ss3
            }

            private readonly ConcurrentQueue<TuiInputEvent> output;
            private readonly StringBuilder parameters = new(16);
            private State state = State.Ground;

            public Parser(ConcurrentQueue<TuiInputEvent> output)
            {
                this.output = output;
            }

            public void Feed(char c)
            {
                switch (state)
                {
                    case State.Ground:
                        FeedGround(c);
                        break;

                    case State.Escape:
                        if (c == '[')
                        {
                            parameters.Clear();
                            state = State.Csi;
                        }
                        else if (c == 'O')
                        {
                            parameters.Clear();
                            state = State.Ss3;
                        }
                        else
                        {
                            Emit(new TuiInputEvent { Key = TuiKey.Escape });
                            state = State.Ground;
                            FeedGround(c);
                        }
                        break;

                    case State.Csi:
                        if (c >= 0x40 && c <= 0x7E)
                        {
                            HandleCsi(c);
                            state = State.Ground;
                        }
                        else if (parameters.Length < 32)
                        {
                            parameters.Append(c);
                        }
                        break;

                    case State.Ss3:
                        HandleSs3(c);
                        state = State.Ground;
                        break;
                }
            }

            private void FeedGround(char c)
            {
                if (c == '\u001b')
                {
                    state = State.Escape;
                    return;
                }

                switch (c)
                {
                    case '\r':
                    case '\n':
                        Emit(new TuiInputEvent { Key = TuiKey.Enter });
                        return;
                    case '\u007f':
                    case '\b':
                        Emit(new TuiInputEvent { Key = TuiKey.Backspace });
                        return;
                    case '\t':
                        Emit(new TuiInputEvent { Key = TuiKey.Tab });
                        return;
                }

                if (c < 32)
                {
                    Emit(new TuiInputEvent { Key = TuiKey.Control, Character = (char)(c + 64) });
                    return;
                }

                Emit(new TuiInputEvent { Key = TuiKey.Character, Character = c });
            }

            private void HandleSs3(char c)
            {
                TuiKey key = c switch
                {
                    'A' => TuiKey.Up,
                    'B' => TuiKey.Down,
                    'C' => TuiKey.Right,
                    'D' => TuiKey.Left,
                    'H' => TuiKey.Home,
                    'F' => TuiKey.End,
                    'P' => TuiKey.Function,
                    'Q' => TuiKey.Function,
                    'R' => TuiKey.Function,
                    'S' => TuiKey.Function,
                    _ => TuiKey.Character
                };

                if (key == TuiKey.Function)
                {
                    int number = c - 'P' + 1;
                    Emit(new TuiInputEvent { Key = TuiKey.Function, FunctionNumber = number });
                    return;
                }

                Emit(new TuiInputEvent { Key = key });
            }

            private void HandleCsi(char final)
            {
                string raw = parameters.ToString();

                // SGR mouse report: <button;column;row M (press) / m (release).
                if (raw.StartsWith('<'))
                {
                    string body = raw[1..];
                    string[] parts = body.Split(';');
                    if (parts.Length == 3 &&
                        int.TryParse(parts[0], out int button) &&
                        int.TryParse(parts[1], out int x) &&
                        int.TryParse(parts[2], out int y))
                    {
                        Emit(new TuiInputEvent
                        {
                            Key = TuiKey.Mouse,
                            MouseButton = button & 0x7F,
                            MouseX = x,
                            MouseY = y,
                            MousePressed = final == 'M'
                        });
                    }
                    return;
                }

                switch (final)
                {
                    case 'A': Emit(new TuiInputEvent { Key = TuiKey.Up }); return;
                    case 'B': Emit(new TuiInputEvent { Key = TuiKey.Down }); return;
                    case 'C': Emit(new TuiInputEvent { Key = TuiKey.Right }); return;
                    case 'D': Emit(new TuiInputEvent { Key = TuiKey.Left }); return;
                    case 'H': Emit(new TuiInputEvent { Key = TuiKey.Home }); return;
                    case 'F': Emit(new TuiInputEvent { Key = TuiKey.End }); return;
                    case 'Z': Emit(new TuiInputEvent { Key = TuiKey.BackTab }); return;
                    case '~':
                    {
                        int number = FirstParameter(raw);
                        TuiKey key = NumberToKey(number);
                        int function = key == TuiKey.Function ? FunctionNumber(number) : 0;
                        Emit(new TuiInputEvent { Key = key, FunctionNumber = function });
                        return;
                    }
                }
            }

            /// <summary>Maps SS3-style "~" keycodes to F1-F12.</summary>
            private static int FunctionNumber(int number) => number switch
            {
                11 => 1,
                12 => 2,
                13 => 3,
                14 => 4,
                15 => 5,
                17 => 6,
                18 => 7,
                19 => 8,
                20 => 9,
                21 => 10,
                23 => 11,
                24 => 12,
                _ => 0
            };

            private static int FirstParameter(string raw)
            {
                int end = raw.IndexOf(';');
                string head = end >= 0 ? raw[..end] : raw;
                return int.TryParse(head, out int value) ? value : 0;
            }

            private static TuiKey NumberToKey(int number) => number switch
            {
                1 => TuiKey.Home,
                2 => TuiKey.Insert,
                3 => TuiKey.Delete,
                4 => TuiKey.End,
                5 => TuiKey.PageUp,
                6 => TuiKey.PageDown,
                11 => TuiKey.Function,
                12 => TuiKey.Function,
                13 => TuiKey.Function,
                14 => TuiKey.Function,
                15 => TuiKey.Function,
                17 => TuiKey.Function,
                18 => TuiKey.Function,
                19 => TuiKey.Function,
                20 => TuiKey.Function,
                21 => TuiKey.Function,
                23 => TuiKey.Function,
                24 => TuiKey.Function,
                _ => TuiKey.Character
            };

            private void Emit(TuiInputEvent value) => output.Enqueue(value);
        }
    }
}
