using System.Globalization;
using System.IO;
using CutMaker.Core;

namespace CutMaker.App;

/// <summary>
/// Headless export: CutMaker.exe --export project.cutmaker output.mp4 [--quality compact|balanced|high] [--audio-bitrate 192].
/// Uses the same renderer as the export dialog, never overwrites sources or the project, and returns 0 on success.
/// Progress and errors go to export-cli.log in the CutMaker data folder.
/// </summary>
internal static class CommandLineExport
{
    internal static bool IsRequested(string[] args) => args.Length > 0 && args[0] == "--export";

    internal static async Task<int> RunAsync(string[] args)
    {
        Directory.CreateDirectory(LayoutSettings.DataDirectory);
        var log = Path.Combine(LayoutSettings.DataDirectory, "export-cli.log");
        void Write(string line) { try { File.AppendAllText(log, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}"); } catch (IOException) { } }
        try
        {
            if (args.Length < 3) throw new ArgumentException("用法：CutMaker.exe --export 專案.cutmaker 輸出.mp4|輸出.mp3 [--quality compact|balanced|high] [--audio-bitrate 128|192|256|320]");
            var projectPath = Path.GetFullPath(args[1]);
            var output = Path.GetFullPath(args[2]);
            var quality = ExportVideoQuality.Balanced;
            var bitrate = 192;
            for (var index = 3; index < args.Length; index++)
            {
                if (args[index] == "--quality" && index + 1 < args.Length)
                    quality = Enum.Parse<ExportVideoQuality>(args[++index], ignoreCase: true);
                else if (args[index] == "--audio-bitrate" && index + 1 < args.Length)
                    bitrate = int.Parse(args[++index], CultureInfo.InvariantCulture);
                else throw new ArgumentException($"無法辨識的參數：{args[index]}");
            }
            Write($"START {projectPath} -> {output} quality={quality} audio={bitrate}k");
            var project = ProjectStore.Load(projectPath);
            var last = -1;
            var progress = new Progress<MediaRenderProgress>(value =>
            {
                var percent = (int)Math.Floor(Math.Clamp(value.Fraction, 0, 1) * 100);
                if (percent >= last + 10 || percent == 100) { last = percent; Write($"PROGRESS {percent}% {value.Message}"); }
            });
            var result = await MediaRenderService.RenderAsync(project, projectPath, output,
                new MediaRenderOptions(VideoQuality: quality, AudioBitrateKbps: bitrate), progress);
            Write($"DONE {result.OutputPath} duration={result.Duration:0.###}s size={result.Width}x{result.Height}");
            return 0;
        }
        catch (Exception error)
        {
            Write("FAILED " + error);
            return 1;
        }
    }
}
