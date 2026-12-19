using System.Globalization;
using System.Text;
using System.Text.Json;

namespace LenovoFanGuard.Core.Diagnostics;

/// <summary>
/// 线程安全、可轮转、故障不外抛的 JSONL 运行时诊断日志写入器。
/// 默认写入 <c>%LocalAppData%\LenovoFanGuard\logs\runtime.jsonl</c>，
/// 避免 CSV 公式注入，并在写入前拒绝符号链接/联接点（ReparsePoint）。
/// </summary>
public sealed class RollingJsonlLogWriter : IDisposable
{
    public const long DefaultMaxFileBytes = 5L * 1024 * 1024;
    public const int DefaultMaxFiles = 5;
    public const string ActiveFileName = "runtime.jsonl";
    private const string RotatedSearchPattern = "runtime-*.jsonl";
    public static readonly TimeSpan DefaultSampleInterval = TimeSpan.FromSeconds(5);

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = false,
    };

    /// <summary>默认日志目录：<c>%LocalAppData%\LenovoFanGuard\logs</c>。</summary>
    public static readonly string DefaultLogDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LenovoFanGuard",
        "logs");

    private readonly string _logDirectory;
    private readonly string? _normalizedDir;
    private readonly long _maxFileBytes;
    private readonly int _maxFiles;
    private readonly TimeSpan _sampleInterval;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _gate = new();

    private DateTimeOffset? _lastWriteUtc;
    private RuntimeLogEntry? _lastEntry;
    private bool _disposed;

    public RollingJsonlLogWriter()
        : this(DefaultLogDirectory)
    {
    }

    public RollingJsonlLogWriter(
        string logDirectory,
        long maxFileBytes = DefaultMaxFileBytes,
        int maxFiles = DefaultMaxFiles,
        TimeSpan? sampleInterval = null,
        Func<DateTimeOffset>? clock = null)
    {
        if (maxFileBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxFileBytes), "maxFileBytes 必须大于 0。");
        }

        if (maxFiles < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxFiles), "maxFiles 必须至少为 1。");
        }

        _logDirectory = logDirectory ?? string.Empty;
        _normalizedDir = TryNormalizeDirectory(_logDirectory);
        _maxFileBytes = maxFileBytes;
        _maxFiles = maxFiles;
        _sampleInterval = sampleInterval switch
        {
            null => DefaultSampleInterval,
            { } interval when interval >= TimeSpan.Zero => interval,
            _ => DefaultSampleInterval,
        };
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>配置的日志目录路径。</summary>
    public string LogDirectory => _logDirectory;

    /// <summary>判断已存在的文件或目录是否为重解析点（符号链接/联接点等）。</summary>
    public static bool IsReparsePoint(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var attributes = File.GetAttributes(path);
        return (attributes & FileAttributes.ReparsePoint) != 0;
    }

    /// <summary>
    /// 写入一条日志记录。按采样间隔节流，但在档位/模式/护航/降频状态变化时立即落盘。
    /// 任何 I/O、路径或序列化错误均静默吸收，绝不向调用方抛异常。
    /// </summary>
    public void Write(RuntimeLogEntry entry)
    {
        if (entry is null)
        {
            return;
        }

        lock (_gate)
        {
            if (_disposed || _normalizedDir is null)
            {
                return;
            }

            try
            {
                var nowUtc = _clock().ToUniversalTime();
                if (!ShouldWrite(entry, nowUtc))
                {
                    return;
                }

                var normalizedDir = _normalizedDir;
                if (Directory.Exists(normalizedDir) && IsReparsePoint(normalizedDir))
                {
                    return;
                }

                if (File.Exists(normalizedDir))
                {
                    return;
                }

                Directory.CreateDirectory(normalizedDir);
                if (IsReparsePoint(normalizedDir))
                {
                    return;
                }

                var activePath = Path.Combine(normalizedDir, ActiveFileName);
                if (File.Exists(activePath) && IsReparsePoint(activePath))
                {
                    return;
                }

                var sanitized = Sanitize(entry);
                var jsonLine = JsonSerializer.Serialize(sanitized, SerializerOptions);
                var lineBytes = Utf8NoBom.GetByteCount(jsonLine) + Utf8NoBom.GetByteCount(Environment.NewLine);

                var currentBytes = File.Exists(activePath) ? new FileInfo(activePath).Length : 0;
                if (currentBytes > 0 && currentBytes + lineBytes > _maxFileBytes)
                {
                    Rotate(normalizedDir, activePath, nowUtc);
                }

                AppendLine(activePath, jsonLine);
                _lastWriteUtc = nowUtc;
                _lastEntry = sanitized;
            }
            catch
            {
                // Fail-safe：日志写入失败不得影响温控、风扇控制或遥测循环。
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
        }
    }

    private bool ShouldWrite(RuntimeLogEntry entry, DateTimeOffset nowUtc)
    {
        if (_lastEntry is null || _lastWriteUtc is null)
        {
            return true;
        }

        if (HasStateChanged(_lastEntry, entry))
        {
            return true;
        }

        if (_sampleInterval == TimeSpan.Zero)
        {
            return true;
        }

        var elapsed = nowUtc - _lastWriteUtc.Value;
        return elapsed >= _sampleInterval || elapsed < TimeSpan.Zero;
    }

    private static bool HasStateChanged(RuntimeLogEntry previous, RuntimeLogEntry current)
        => !string.Equals(previous.FanLevel, current.FanLevel, StringComparison.Ordinal)
           || !string.Equals(previous.Mode, current.Mode, StringComparison.Ordinal)
           || previous.SleepGuardActive != current.SleepGuardActive
           || previous.BlackoutTemporary != current.BlackoutTemporary
           || previous.IsThermalThrottling != current.IsThermalThrottling;

    private static RuntimeLogEntry Sanitize(RuntimeLogEntry entry)
        => entry with
        {
            TimestampUtc = entry.TimestampUtc.ToUniversalTime(),
            CpuPackageTempC = FiniteOrNull(entry.CpuPackageTempC),
            MaxCoreTempC = FiniteOrNull(entry.MaxCoreTempC),
            PackagePowerW = FiniteOrNull(entry.PackagePowerW),
            CpuUsagePercent = FiniteOrNull(entry.CpuUsagePercent),
        };

    private static double? FiniteOrNull(double? value)
        => value is { } d && double.IsFinite(d) ? d : null;

    private static void AppendLine(string activePath, string jsonLine)
    {
        using var stream = new FileStream(
            activePath,
            FileMode.Append,
            FileAccess.Write,
            FileShare.ReadWrite | FileShare.Delete);
        using var writer = new StreamWriter(stream, Utf8NoBom);
        writer.WriteLine(jsonLine);
        writer.Flush();
    }

    private void Rotate(string normalizedDir, string activePath, DateTimeOffset nowUtc)
    {
        if (_maxFiles <= 1)
        {
            if (File.Exists(activePath) && !IsReparsePoint(activePath))
            {
                File.Delete(activePath);
            }

            PruneRotatedFiles(normalizedDir, maxRotatedToKeep: 0);
            return;
        }

        if (File.Exists(activePath) && !IsReparsePoint(activePath))
        {
            var rotatedPath = BuildUniqueRotatedPath(normalizedDir, nowUtc);
            File.Move(activePath, rotatedPath);
        }

        PruneRotatedFiles(normalizedDir, maxRotatedToKeep: _maxFiles - 1);
    }

    private static string? TryNormalizeDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch
        {
            return null;
        }
    }

    private static string BuildUniqueRotatedPath(string normalizedDir, DateTimeOffset nowUtc)
    {
        var stamp = nowUtc.ToUniversalTime().ToString("yyyyMMdd-HHmmssfff", CultureInfo.InvariantCulture);
        var counter = 0;
        string candidate;
        do
        {
            candidate = Path.Combine(normalizedDir, $"runtime-{stamp}-{counter:D5}.jsonl");
            counter++;
        }
        while (File.Exists(candidate));

        return candidate;
    }

    private static void PruneRotatedFiles(string normalizedDir, int maxRotatedToKeep)
    {
        var rotatedFiles = new List<string>();
        foreach (var path in Directory.GetFiles(normalizedDir, RotatedSearchPattern))
        {
            try
            {
                if (!IsReparsePoint(path))
                {
                    rotatedFiles.Add(path);
                }
            }
            catch
            {
                // Ignore vanished/inaccessible files during pruning.
            }
        }

        rotatedFiles.Sort((a, b) => string.Compare(
            Path.GetFileName(a),
            Path.GetFileName(b),
            StringComparison.Ordinal));

        var excess = rotatedFiles.Count - maxRotatedToKeep;
        for (var i = 0; i < excess; i++)
        {
            try
            {
                File.Delete(rotatedFiles[i]);
            }
            catch
            {
                // Ignore locked/vanished rotated files so current log append still proceeds.
            }
        }
    }
}
