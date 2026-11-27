using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ShiJing.Utils.Logger;

namespace ShiJing.Services
{
    /// <summary>
    /// 通过随应用分发的 ffprobe.exe 读取视频时长（零 NuGet 依赖，直接调用可执行文件）。
    ///
    /// exe 由 Directory.Build.targets 在构建后复制到输出目录的 ffmpeg\ 下，
    /// 找不到时回退系统 PATH；两者都没有时整体降级，Duration 保持 null（卡片显示 --:--）。
    /// 单次调用有超时和进程清理，批量扫描的并发限制由 VideoFileService 负责。
    /// </summary>
    public class FFprobeService
    {
        /// <summary>单次探测超时，防止损坏/网络盘上的文件把扫描卡死。</summary>
        public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);

        /// <summary>ffprobe 所在目录（默认应用目录下的 ffmpeg\）。</summary>
        public string BinaryDirectory { get; }

        private readonly string? _ffprobePath;

        public FFprobeService(string? binaryDirectory = null)
        {
            BinaryDirectory = binaryDirectory
                ?? Path.Combine(AppContext.BaseDirectory, "ffmpeg");
            _ffprobePath = ResolveFFprobePath(BinaryDirectory);

            if (_ffprobePath is null)
            {
                AppLogger.Warning(
                    $"未找到 ffprobe.exe（已检查 {BinaryDirectory} 与 PATH），视频时长将显示 --:--");
            }
        }

        /// <summary>是否具备读取时长的能力；为 false 时所有调用直接返回 null。</summary>
        public bool IsAvailable => _ffprobePath is not null;

        /// <summary>
        /// 读取单个视频的时长。失败（文件损坏、格式不支持、超时、未部署 ffprobe）时返回 null，
        /// 不抛异常，保证文件夹扫描不会被某个坏文件中断。
        /// </summary>
        public async Task<TimeSpan?> ReadDurationAsync(
            string videoPath,
            CancellationToken cancellationToken = default)
        {
            if (_ffprobePath is null || string.IsNullOrWhiteSpace(videoPath) || !File.Exists(videoPath))
                return null;

            try
            {
                var startInfo = new ProcessStartInfo(_ffprobePath)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                };

                // ArgumentList 逐项传参，中文路径 / 带空格路径都不需要手工加引号。
                // -show_entries 一次取 format.duration、format.tags.DURATION 与流级 duration，
                // 前者为 N/A（部分 ts/mkv）时由后两者兜底。
                foreach (var argument in new[]
                {
                    "-v", "error",
                    "-show_entries", "format=duration:stream=duration:format_tags=DURATION",
                    "-of", "json",
                    videoPath,
                })
                {
                    startInfo.ArgumentList.Add(argument);
                }

                using var process = Process.Start(startInfo);
                if (process is null)
                    return null;

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(Timeout);

                var stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
                var stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

                try
                {
                    await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
                    var stdout = await stdoutTask.ConfigureAwait(false);
                    var stderr = await stderrTask.ConfigureAwait(false);

                    if (process.ExitCode != 0)
                    {
                        AppLogger.Debug($"ffprobe 读取失败：{videoPath}，{stderr.Trim()}");
                        return null;
                    }

                    return ParseDuration(stdout);
                }
                catch (OperationCanceledException)
                {
                    // 超时或外部取消：杀掉进程树，避免残留 ffprobe.exe。
                    try
                    {
                        if (!process.HasExited)
                            process.Kill(entireProcessTree: true);
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Debug($"终止 ffprobe 进程失败：{videoPath}，{ex.Message}");
                    }

                    AppLogger.Debug($"ffprobe 超时/取消：{videoPath}");
                    return null;
                }
            }
            catch (Exception ex)
            {
                // 单个文件失败不能影响整批扫描，细节只记 Debug，避免刷屏。
                AppLogger.Debug($"ffprobe 调用异常：{videoPath}，{ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// 解析 ffprobe 的 JSON：优先 format.duration，其次 format.tags.DURATION（HH:MM:SS），
        /// 最后取第一个有效的流级 duration。"N/A" 与非法值会被跳过。
        /// </summary>
        internal static TimeSpan? ParseDuration(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return null;

            try
            {
                using var document = JsonDocument.Parse(json);
                var root = document.RootElement;

                if (root.TryGetProperty("format", out var format))
                {
                    if (format.TryGetProperty("duration", out var duration)
                        && TryParseSeconds(duration, out var value))
                    {
                        return value;
                    }

                    if (format.TryGetProperty("tags", out var tags)
                        && tags.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var tag in tags.EnumerateObject())
                        {
                            if (!string.Equals(tag.Name, "DURATION", StringComparison.OrdinalIgnoreCase)
                                || tag.Value.ValueKind != JsonValueKind.String)
                            {
                                continue;
                            }

                            if (TimeSpan.TryParse(tag.Value.GetString(), CultureInfo.InvariantCulture, out var tagged)
                                && tagged > TimeSpan.Zero)
                            {
                                return tagged;
                            }
                        }
                    }
                }

                if (root.TryGetProperty("streams", out var streams)
                    && streams.ValueKind == JsonValueKind.Array)
                {
                    foreach (var stream in streams.EnumerateArray())
                    {
                        if (stream.ValueKind == JsonValueKind.Object
                            && stream.TryGetProperty("duration", out var streamDuration)
                            && TryParseSeconds(streamDuration, out var value))
                        {
                            return value;
                        }
                    }
                }
            }
            catch (JsonException ex)
            {
                AppLogger.Debug($"ffprobe 输出解析失败：{ex.Message}");
            }

            return null;
        }

        private static bool TryParseSeconds(JsonElement element, out TimeSpan result)
        {
            result = default;
            if (element.ValueKind != JsonValueKind.String && element.ValueKind != JsonValueKind.Number)
                return false;

            var text = element.ValueKind == JsonValueKind.String
                ? element.GetString()
                : element.GetRawText();

            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
                || double.IsNaN(seconds)
                || double.IsInfinity(seconds)
                || seconds <= 0)
            {
                return false;
            }

            result = TimeSpan.FromSeconds(seconds);
            return true;
        }

        private static string? ResolveFFprobePath(string binaryDirectory)
        {
            var local = Path.Combine(binaryDirectory, "ffprobe.exe");
            if (File.Exists(local))
                return local;

            // 开发机上也可能只把 ffmpeg 加进了 PATH：逐段查找，避免依赖 shell 解析。
            var pathVariable = Environment.GetEnvironmentVariable("PATH");
            if (string.IsNullOrWhiteSpace(pathVariable))
                return null;

            foreach (var directory in pathVariable.Split(Path.PathSeparator,
                         StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                try
                {
                    var candidate = Path.Combine(directory.Trim('"'), "ffprobe.exe");
                    if (File.Exists(candidate))
                        return candidate;
                }
                catch (ArgumentException)
                {
                    // PATH 里可能混有非法路径片段，跳过即可。
                }
            }

            return null;
        }
    }
}
