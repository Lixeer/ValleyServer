using System;
using System.Reflection;
using System.Runtime.InteropServices;

namespace HeadlessServer.Cli
{
    /// <summary>Startup splash and the final "server ready" summary panel.</summary>
    public static class Banner
    {
        private static readonly string[] Art =
        {
            "██╗   ██╗ ██╗      ███████╗",
            "██║   ██║ ██║      ██╔════╝",
            "██║   ██║ ██║      ███████╗",
            "╚██╗ ██╔╝ ██║      ╚════██║",
            " ╚████╔╝  ███████╗ ███████║",
            "  ╚═══╝   ╚══════╝ ╚══════╝",
        };

        // Stardew palette: spring-leaf green fading into sky blue.
        private static readonly (int R, int G, int B) GradientFrom = (126, 214, 96);
        private static readonly (int R, int G, int B) GradientTo = (86, 180, 233);

        public static string Version
        {
            get
            {
                Assembly asm = typeof(Banner).Assembly;
                string? info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
                if (!string.IsNullOrWhiteSpace(info))
                {
                    int plus = info.IndexOf('+');
                    return plus > 0 ? info[..plus] : info;
                }
                return asm.GetName().Version?.ToString(3) ?? "0.0.0";
            }
        }

        public static void Print()
        {
            const string margin = "   ";
            int span = 0;
            foreach (string row in Art)
                span = Math.Max(span, row.Length);

            Terminal.WriteLine();
            foreach (string row in Art)
                Terminal.WriteLine(margin + Style.Gradient(row, GradientFrom, GradientTo, span));

            Terminal.WriteLine();
            Terminal.WriteLine(margin + Style.Paint("ValleyServer", Style.Bold, Style.BrightWhite)
                                      + Style.Paint($"  v{Version}", Style.Gray)
                                      + Style.Paint("  ·  Stardew Valley Dedicated Headless Host", Style.Gray));
            Terminal.WriteLine(margin + Style.Paint(
                $".NET {Environment.Version}  ·  {RuntimeInformation.OSDescription.Trim()} ({RuntimeInformation.ProcessArchitecture})  ·  PID {Environment.ProcessId}",
                Style.Gray));
            Terminal.WriteLine();
        }

        /// <summary>Prints a framed panel announcing that the server accepts players.</summary>
        public static void PrintReady(TimeSpan startup, int port, string world, int maxFarmhands)
        {
            string[] rows =
            {
                Style.Paint("●", Style.BrightGreen) + " " + Style.Paint("Server is ready", Style.Bold, Style.BrightWhite)
                    + Style.Paint($"  (started in {startup.TotalSeconds:0.0}s)", Style.Gray),
                "",
                KeyValue("Listening", $"UDP 0.0.0.0:{port}"),
                KeyValue("World", world),
                KeyValue("Farmhands", $"up to {maxFarmhands}"),
                "",
                Style.Paint("Type ", Style.Gray) + Style.Paint("help", Style.Bold, Style.Cyan)
                    + Style.Paint(" for commands, ", Style.Gray) + Style.Paint("stop", Style.Bold, Style.Cyan)
                    + Style.Paint(" or Ctrl+C to shut down.", Style.Gray),
            };

            ConsoleUi.Box(rows, Style.Green);
        }

        private static string KeyValue(string key, string value) =>
            Style.Paint(key.PadRight(11), Style.Gray) + Style.Paint(value, Style.BrightWhite);
    }
}
