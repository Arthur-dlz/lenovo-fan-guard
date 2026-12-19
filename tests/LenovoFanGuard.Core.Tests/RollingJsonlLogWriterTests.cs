using System.Diagnostics;
using System.Text.Json;
using LenovoFanGuard.Core.Diagnostics;
using Xunit;

namespace LenovoFanGuard.Core.Tests;

public sealed class RollingJsonlLogWriterTests : IDisposable
{
    private readonly string _tempDir;

    public RollingJsonlLogWriterTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"lfg-log-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Ignore temp cleanup failures on Windows.
        }
    }

    private static RuntimeLogEntry CreateEntry(
        DateTimeOffset? timestampUtc = null,
        double? cpuPackageTempC = 65.5,
        double? maxCoreTempC = 68.0,
        double? packagePowerW = 42.25,
        double? cpuUsagePercent = 37.5,
        bool isThermalThrottling = false,
        string fanLevel = "DytcPerformance",
        string mode = "Auto",
        bool sleepGuardActive = false,
        bool blackoutTemporary = false,
        string telemetrySource = "LibreHardwareMonitor",
        string probeDiagnosticState = "Ok")
        => new(
            TimestampUtc: timestampUtc ?? new DateTimeOffset(2026, 12, 19, 13, 30, 0, TimeSpan.Zero),
            CpuPackageTempC: cpuPackageTempC,
            MaxCoreTempC: maxCoreTempC,
            PackagePowerW: packagePowerW,
            CpuUsagePercent: cpuUsagePercent,
            IsThermalThrottling: isThermalThrottling,
            FanLevel: fanLevel,
            Mode: mode,
            SleepGuardActive: sleepGuardActive,
            BlackoutTemporary: blackoutTemporary,
            TelemetrySource: telemetrySource,
            ProbeDiagnosticState: probeDiagnosticState);

    [Fact]
    public void Write_SerializesValidJsonlWithExpectedFieldsAndThrottlingPassthrough()
    {
        var now = new DateTimeOffset(2026, 12, 19, 13, 30, 0, TimeSpan.Zero);
        using var writer = new RollingJsonlLogWriter(
            _tempDir,
            sampleInterval: TimeSpan.FromSeconds(5),
            clock: () => now);

        writer.Write(CreateEntry(timestampUtc: now, isThermalThrottling: true));

        var logPath = Path.Combine(_tempDir, "runtime.jsonl");
        Assert.True(File.Exists(logPath));
        var lines = File.ReadAllLines(logPath);
        Assert.Single(lines);

        using var doc = JsonDocument.Parse(lines[0]);
        var root = doc.RootElement;
        Assert.Equal("2026-12-19T13:30:00+00:00", root.GetProperty("TimestampUtc").GetString());
        Assert.Equal(65.5, root.GetProperty("CpuPackageTempC").GetDouble());
        Assert.Equal(68.0, root.GetProperty("MaxCoreTempC").GetDouble());
        Assert.Equal(42.25, root.GetProperty("PackagePowerW").GetDouble());
        Assert.Equal(37.5, root.GetProperty("CpuUsagePercent").GetDouble());
        Assert.True(root.GetProperty("IsThermalThrottling").GetBoolean());
        Assert.Equal("DytcPerformance", root.GetProperty("FanLevel").GetString());
        Assert.Equal("Auto", root.GetProperty("Mode").GetString());
        Assert.False(root.GetProperty("SleepGuardActive").GetBoolean());
        Assert.False(root.GetProperty("BlackoutTemporary").GetBoolean());
        Assert.Equal("LibreHardwareMonitor", root.GetProperty("TelemetrySource").GetString());
        Assert.Equal("Ok", root.GetProperty("ProbeDiagnosticState").GetString());
    }

    [Fact]
    public void Write_SanitizesNonFiniteDoublesToNull()
    {
        var now = new DateTimeOffset(2026, 12, 19, 13, 31, 0, TimeSpan.Zero);
        using var writer = new RollingJsonlLogWriter(
            _tempDir,
            sampleInterval: TimeSpan.Zero,
            clock: () => now);

        writer.Write(CreateEntry(
            timestampUtc: now,
            cpuPackageTempC: double.NaN,
            maxCoreTempC: double.PositiveInfinity,
            packagePowerW: double.NegativeInfinity,
            cpuUsagePercent: 12.0));

        var line = Assert.Single(File.ReadAllLines(Path.Combine(_tempDir, "runtime.jsonl")));
        using var doc = JsonDocument.Parse(line);
        var root = doc.RootElement;
        Assert.Equal(JsonValueKind.Null, root.GetProperty("CpuPackageTempC").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("MaxCoreTempC").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("PackagePowerW").ValueKind);
        Assert.Equal(12.0, root.GetProperty("CpuUsagePercent").GetDouble());
    }

    [Fact]
    public void Write_RotatesAndPrunesBeyondMaxFilesWithoutTouchingUnrelatedFiles()
    {
        var unrelatedPath = Path.Combine(_tempDir, "keep-me.txt");
        File.WriteAllText(unrelatedPath, "do not delete");

        var now = new DateTimeOffset(2026, 12, 19, 13, 32, 0, TimeSpan.Zero);
        using var writer = new RollingJsonlLogWriter(
            _tempDir,
            maxFileBytes: 420,
            maxFiles: 3,
            sampleInterval: TimeSpan.Zero,
            clock: () => now);

        for (var i = 0; i < 10; i++)
        {
            now = now.AddSeconds(1);
            writer.Write(CreateEntry(timestampUtc: now, cpuPackageTempC: 50 + i));
        }

        var runtimeFiles = Directory.GetFiles(_tempDir, "runtime*.jsonl");
        Assert.True(runtimeFiles.Length <= 3, $"Expected <= 3 runtime files, got {runtimeFiles.Length}.");
        Assert.True(File.Exists(Path.Combine(_tempDir, "runtime.jsonl")));
        Assert.True(File.Exists(unrelatedPath));
    }

    [Fact]
    public void Write_ThrottlesSteadyStateButWritesImmediatelyOnStateChanges()
    {
        var now = new DateTimeOffset(2026, 12, 19, 13, 35, 0, TimeSpan.Zero);
        using var writer = new RollingJsonlLogWriter(
            _tempDir,
            sampleInterval: TimeSpan.FromSeconds(5),
            clock: () => now);

        writer.Write(CreateEntry(timestampUtc: now, fanLevel: "DytcPerformance", mode: "Auto"));

        now = now.AddSeconds(2);
        writer.Write(CreateEntry(timestampUtc: now, fanLevel: "DytcPerformance", mode: "Auto", cpuPackageTempC: 66.0));

        now = now.AddSeconds(1);
        writer.Write(CreateEntry(timestampUtc: now, fanLevel: "MaxCooling", mode: "ForceMax"));

        now = now.AddSeconds(1);
        writer.Write(CreateEntry(timestampUtc: now, fanLevel: "MaxCooling", mode: "ForceMax", sleepGuardActive: true));

        now = now.AddSeconds(1);
        writer.Write(CreateEntry(timestampUtc: now, fanLevel: "MaxCooling", mode: "ForceMax", sleepGuardActive: true, isThermalThrottling: true));

        now = now.AddSeconds(2);
        writer.Write(CreateEntry(timestampUtc: now, fanLevel: "MaxCooling", mode: "ForceMax", sleepGuardActive: true, isThermalThrottling: true));

        now = now.AddSeconds(3);
        writer.Write(CreateEntry(timestampUtc: now, fanLevel: "MaxCooling", mode: "ForceMax", sleepGuardActive: true, isThermalThrottling: true));

        var lines = File.ReadAllLines(Path.Combine(_tempDir, "runtime.jsonl"));
        Assert.Equal(5, lines.Length);
    }

    [Fact]
    public void Write_NeverThrowsForInvalidPathOrDisposedWriter()
    {
        var fileAsDir = Path.Combine(_tempDir, "not-a-dir.txt");
        File.WriteAllText(fileAsDir, "occupied");

        using (var invalidWriter = new RollingJsonlLogWriter(fileAsDir, sampleInterval: TimeSpan.Zero))
        {
            var ex = Record.Exception(() => invalidWriter.Write(CreateEntry()));
            Assert.Null(ex);
        }

        using (var emptyWriter = new RollingJsonlLogWriter("   ", sampleInterval: TimeSpan.Zero))
        {
            var ex = Record.Exception(() => emptyWriter.Write(CreateEntry()));
            Assert.Null(ex);
        }

        var disposedWriter = new RollingJsonlLogWriter(_tempDir, sampleInterval: TimeSpan.Zero);
        disposedWriter.Dispose();
        var disposedEx = Record.Exception(() => disposedWriter.Write(CreateEntry()));
        Assert.Null(disposedEx);
        Assert.False(File.Exists(Path.Combine(_tempDir, "runtime.jsonl")));
    }

    [Fact]
    public void Write_MaxFilesOne_PrunesPreexistingRotatedFiles()
    {
        var staleRotated = Path.Combine(_tempDir, "runtime-20261218-000000000-00000.jsonl");
        File.WriteAllText(staleRotated, "{}\n");
        var unrelatedPath = Path.Combine(_tempDir, "keep-me.txt");
        File.WriteAllText(unrelatedPath, "do not delete");

        var now = new DateTimeOffset(2026, 12, 19, 13, 33, 0, TimeSpan.Zero);
        using var writer = new RollingJsonlLogWriter(
            _tempDir,
            maxFileBytes: 420,
            maxFiles: 1,
            sampleInterval: TimeSpan.Zero,
            clock: () => now);

        writer.Write(CreateEntry(timestampUtc: now, cpuPackageTempC: 55));
        now = now.AddSeconds(1);
        writer.Write(CreateEntry(timestampUtc: now, cpuPackageTempC: 56));

        var runtimeFiles = Directory.GetFiles(_tempDir, "runtime*.jsonl");
        Assert.Single(runtimeFiles);
        Assert.Equal("runtime.jsonl", Path.GetFileName(runtimeFiles[0]));
        Assert.False(File.Exists(staleRotated));
        Assert.True(File.Exists(unrelatedPath));
    }

    [Fact]
    public void Write_RejectsReparsePointDirectoryWithoutWriting()
    {
        var realTarget = Path.Combine(_tempDir, "real-target");
        Directory.CreateDirectory(realTarget);
        var linkPath = Path.Combine(_tempDir, "link-logs");

        if (!TryCreateDirectoryLink(linkPath, realTarget))
        {
            return;
        }

        try
        {
            Assert.True(RollingJsonlLogWriter.IsReparsePoint(linkPath));
            using var writer = new RollingJsonlLogWriter(linkPath, sampleInterval: TimeSpan.Zero);
            var ex = Record.Exception(() => writer.Write(CreateEntry()));
            Assert.Null(ex);
            Assert.False(File.Exists(Path.Combine(realTarget, "runtime.jsonl")));
        }
        finally
        {
            try
            {
                if (Directory.Exists(linkPath))
                {
                    Directory.Delete(linkPath, recursive: false);
                }
            }
            catch
            {
                // Best-effort link cleanup.
            }
        }
    }

    private static bool TryCreateDirectoryLink(string link, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(link, target);
            return Directory.Exists(link);
        }
        catch
        {
            // symlink 需特权或开发者模式；回落 junction。
        }

        try
        {
            var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return false;
            }

            proc.WaitForExit(10_000);
            return proc.ExitCode == 0 && Directory.Exists(link);
        }
        catch
        {
            return false;
        }
    }
}
