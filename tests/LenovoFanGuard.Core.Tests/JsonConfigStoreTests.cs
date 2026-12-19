using System.Reflection;
using System.Text.Json;
using LenovoFanGuard.Core.Control;
using LenovoFanGuard.Core.Persistence;
using Xunit;

namespace LenovoFanGuard.Core.Tests;

/// <summary>
/// JsonConfigStore 配置读写契约：默认路径、路径归一化、缺省值、损坏文件容错与往返持久化。
/// 所有用例只使用 OS 临时目录下的独立 guid 目录，不读写真实 %AppData%，不改进程 CWD。
/// </summary>
public sealed class JsonConfigStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "LenovoFanGuard.Tests", Guid.NewGuid().ToString("N"));

    private string ConfigPath => Path.Combine(_root, "config.json");

    private JsonConfigStore NewStore() => new(ConfigPath);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static void AssertDefaults(ThermalPolicyConfig cfg)
    {
        // 数值默认与清洗器常量同源：AssertDefaults 被缺省/语法损坏/语义损坏/文件锁四处调用，
        // 改这里一处即锁四处，持久化默认值与 Control 层默认值不会再各写一份字面量而悄悄漂移。
        Assert.Equal(ThermalMode.Auto, cfg.Mode);
        Assert.Equal(ThermalPolicyConfigSanitizer.DefaultHighThresholdCelsius, cfg.HighThresholdCelsius);
        Assert.Equal(ThermalPolicyConfigSanitizer.DefaultLowThresholdCelsius, cfg.LowThresholdCelsius);
        Assert.Equal(ThermalPolicyConfigSanitizer.DefaultHighDwellSeconds, cfg.HighDwellSeconds);
        Assert.Equal(ThermalPolicyConfigSanitizer.DefaultLowDwellSeconds, cfg.LowDwellSeconds);
        Assert.Equal(ThermalPolicyConfigSanitizer.DefaultForceMaxTimeout, cfg.ForceMaxTimeout);
        Assert.Equal(ThermalPolicyConfigSanitizer.DefaultCpuThresholdPercent, cfg.CpuUsageThresholdPercent);
        Assert.False(cfg.SleepGuardEnabled);
        Assert.False(cfg.BlackoutScreenEnabled);
        Assert.False(cfg.SuppressPawnIoPrompt);
    }

    [Fact]
    public void DefaultConfigPath_IsUnderAppDataLenovoFanGuard()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        Assert.False(string.IsNullOrWhiteSpace(appData));
        Assert.Equal(
            Path.Combine(appData, "LenovoFanGuard", "config.json"),
            JsonConfigStore.DefaultConfigPath);
        Assert.True(Path.IsPathRooted(JsonConfigStore.DefaultConfigPath));
    }

    [Fact]
    public void ParameterlessConstructor_UsesNormalizedDefaultConfigPath()
    {
        var store = new JsonConfigStore();

        Assert.Equal(Path.GetFullPath(JsonConfigStore.DefaultConfigPath), store.ConfigPath);
        Assert.True(Path.IsPathRooted(store.ConfigPath));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Constructor_RejectsNullOrWhiteSpacePath(string path)
    {
        Assert.Throws<ArgumentException>(() => new JsonConfigStore(path));
    }

    [Fact]
    public void Constructor_RejectsPathWithNullCharacter()
    {
        Assert.Throws<ArgumentException>(() => new JsonConfigStore("bad\0path.json"));
    }

    [Fact]
    public void Constructor_RejectsDirectoryRootPath()
    {
        var root = Path.GetPathRoot(Environment.CurrentDirectory)!;

        Assert.Throws<ArgumentException>(() => new JsonConfigStore(root));
    }

    [Fact]
    public void Constructor_NormalizesRelativePath_WithoutTouchingDiskOrCurrentDirectory()
    {
        var cwdBefore = Environment.CurrentDirectory;
        var relative = Path.Combine("nested", "config.json");

        var store = new JsonConfigStore(relative);

        Assert.Equal(Path.GetFullPath(relative), store.ConfigPath);
        Assert.True(Path.IsPathRooted(store.ConfigPath));
        Assert.False(string.IsNullOrEmpty(Path.GetDirectoryName(store.ConfigPath)));
        Assert.Equal(cwdBefore, Environment.CurrentDirectory);
        Assert.False(File.Exists(store.ConfigPath));
    }

    [Fact]
    public void Load_MissingFile_ReturnsDefaults_AndDoesNotCreateAnything()
    {
        var store = NewStore();

        var cfg = store.Load();

        AssertDefaults(cfg);
        Assert.False(File.Exists(ConfigPath));
        Assert.False(Directory.Exists(_root));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-json")]
    [InlineData("null")]
    [InlineData("[]")]
    public void Load_CorruptJson_ReturnsDefaults_AndKeepsOriginalFile(string content)
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(ConfigPath, content);

        var cfg = NewStore().Load();

        AssertDefaults(cfg);
        Assert.True(File.Exists(ConfigPath));
        Assert.Equal(content, File.ReadAllText(ConfigPath));
    }

    [Fact]
    public void Load_PartialJson_FillsDefaultsAndIgnoresUnknownFields()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(ConfigPath, """{"HighThresholdCelsius":78,"UnknownField":42}""");

        var cfg = NewStore().Load();

        Assert.Equal(78, cfg.HighThresholdCelsius);
        Assert.Equal(ThermalMode.Auto, cfg.Mode);
        Assert.Equal(ThermalPolicyConfigSanitizer.DefaultLowThresholdCelsius, cfg.LowThresholdCelsius);
        Assert.Equal(ThermalPolicyConfigSanitizer.DefaultHighDwellSeconds, cfg.HighDwellSeconds);
        Assert.Equal(ThermalPolicyConfigSanitizer.DefaultLowDwellSeconds, cfg.LowDwellSeconds);
        Assert.Equal(ThermalPolicyConfigSanitizer.DefaultForceMaxTimeout, cfg.ForceMaxTimeout);
        Assert.Equal(ThermalPolicyConfigSanitizer.DefaultCpuThresholdPercent, cfg.CpuUsageThresholdPercent);
        Assert.False(cfg.SleepGuardEnabled);
        Assert.False(cfg.BlackoutScreenEnabled);
        Assert.False(cfg.SuppressPawnIoPrompt);
    }

    // 本测试是「Mode 落盘文本形态」的唯一承担者：只读 JSON 文本、不做反序列化。
    [Theory]
    [InlineData(ThermalMode.Auto)]
    [InlineData(ThermalMode.ForceMax)]
    [InlineData(ThermalMode.Normal)]
    public void Save_CreatesDirectory_AndWritesAllNineKeysWithModeAsString(ThermalMode mode)
    {
        var store = NewStore();

        store.Save(new ThermalPolicyConfig { Mode = mode });

        Assert.True(File.Exists(ConfigPath));
        using var doc = JsonDocument.Parse(File.ReadAllText(ConfigPath));
        var root = doc.RootElement;
        Assert.Equal(JsonValueKind.Object, root.ValueKind);
        foreach (var key in new[]
                 {
                     "Mode", "HighThresholdCelsius", "LowThresholdCelsius", "HighDwellSeconds",
                     "LowDwellSeconds", "ForceMaxTimeout", "CpuUsageThresholdPercent",
                     "SleepGuardEnabled", "BlackoutScreenEnabled", "SuppressPawnIoPrompt",
                 })
        {
            Assert.True(root.TryGetProperty(key, out _), $"缺少配置键 {key}");
        }

        // 形态锁：落盘文本必须是枚举名（String 而非数字），且与本次保存的模式一致。
        Assert.Equal(JsonValueKind.String, root.GetProperty("Mode").ValueKind);
        Assert.Equal(mode.ToString(), root.GetProperty("Mode").GetString());
    }

    // 本测试是「反序列化值往返」的唯一承担者：与上面的形态锁同时绿才算三模式读写对称
    // （写 ForceMax 读回 Auto 这类不对称只有这里的 loaded.Mode 断言能抓到）。
    [Theory]
    [InlineData(ThermalMode.Auto)]
    [InlineData(ThermalMode.ForceMax)]
    [InlineData(ThermalMode.Normal)]
    public void SaveThenLoad_RoundTripsAllNineFields(ThermalMode mode)
    {
        var store = NewStore();
        var original = new ThermalPolicyConfig
        {
            Mode = mode,
            HighThresholdCelsius = 79,
            LowThresholdCelsius = 62,
            HighDwellSeconds = 4,
            LowDwellSeconds = 6,
            ForceMaxTimeout = TimeSpan.FromMinutes(150),
            CpuUsageThresholdPercent = 90,
            SleepGuardEnabled = true,
            BlackoutScreenEnabled = true,
            SuppressPawnIoPrompt = true,
        };

        store.Save(original);
        var loaded = store.Load();

        Assert.Equal(original.Mode, loaded.Mode);
        Assert.Equal(original.HighThresholdCelsius, loaded.HighThresholdCelsius);
        Assert.Equal(original.LowThresholdCelsius, loaded.LowThresholdCelsius);
        Assert.Equal(original.HighDwellSeconds, loaded.HighDwellSeconds);
        Assert.Equal(original.LowDwellSeconds, loaded.LowDwellSeconds);
        Assert.Equal(original.ForceMaxTimeout, loaded.ForceMaxTimeout);
        Assert.Equal(original.CpuUsageThresholdPercent, loaded.CpuUsageThresholdPercent);
        Assert.Equal(original.SleepGuardEnabled, loaded.SleepGuardEnabled);
        Assert.Equal(original.BlackoutScreenEnabled, loaded.BlackoutScreenEnabled);
        Assert.Equal(original.SuppressPawnIoPrompt, loaded.SuppressPawnIoPrompt);
    }

    [Fact]
    public void SaveTwice_Overwrites_AndLeavesNoTempFiles()
    {
        var store = NewStore();
        store.Save(new ThermalPolicyConfig { HighThresholdCelsius = 76 });
        store.Save(new ThermalPolicyConfig { HighThresholdCelsius = 77 });

        Assert.Equal(77, store.Load().HighThresholdCelsius);
        var file = Assert.Single(Directory.GetFiles(_root));
        Assert.Equal("config.json", Path.GetFileName(file));
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    [Fact]
    public void Save_WhenTargetCannotBeReplaced_ThrowsAndLeavesOldFileIntact_WithoutTempFiles()
    {
        var store = NewStore();
        var oldJson = """{"HighThresholdCelsius":70}""";
        Directory.CreateDirectory(_root);
        File.WriteAllText(ConfigPath, oldJson);

        // 持有目标文件的读句柄，共享模式允许写入但不允许删除：原子替换
        // （临时文件 + File.Move overwrite）必须失败并保留旧文件完整；若 Save 退化为
        // 直接覆写目标（FileMode.Create 截断），本断言会失败——以此锁住原子语义。
        using (var hold = new FileStream(ConfigPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            var ex = Record.Exception(
                () => store.Save(new ThermalPolicyConfig { HighThresholdCelsius = 80 }));
            Assert.NotNull(ex);
            Assert.True(
                ex is IOException or UnauthorizedAccessException,
                $"原子替换被目标锁阻断时应抛 IO/访问异常，实际抛出 {ex.GetType().Name}：{ex.Message}");
        }

        Assert.Equal(oldJson, File.ReadAllText(ConfigPath));
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    [Fact]
    public void Save_NullConfig_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => NewStore().Save(null!));
    }

    [Fact]
    public void Save_JsonKeysMatchThermalPolicyConfigPublicSettableProperties()
    {
        var store = NewStore();

        store.Save(new ThermalPolicyConfig());

        using var doc = JsonDocument.Parse(File.ReadAllText(ConfigPath));
        var savedKeys = doc.RootElement.EnumerateObject()
            .Select(p => p.Name)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToArray();
        var configKeys = typeof(ThermalPolicyConfig)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetMethod?.IsPublic == true && p.SetMethod?.IsPublic == true)
            .Select(p => p.Name)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToArray();

        // 新增配置项若忘写/多写会直接红：锁 Save 键集合与 ThermalPolicyConfig 可写属性一致。
        Assert.Equal(configKeys, savedKeys);
    }

    [Theory]
    [InlineData("""{"Mode":"Bogus"}""")]
    [InlineData("""{"HighThresholdCelsius":"hot"}""")]
    [InlineData("""{"ForceMaxTimeout":"not-a-timespan"}""")]
    [InlineData("""{"SleepGuardEnabled":123}""")]
    public void Load_SemanticallyInvalidJson_ReturnsDefaults_AndKeepsOriginal(string content)
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(ConfigPath, content);

        var cfg = NewStore().Load();

        // 语义损坏（非法枚举/错类型/坏 TimeSpan/错 bool）与语法损坏同口径：回默认、不删不改原文件。
        AssertDefaults(cfg);
        Assert.True(File.Exists(ConfigPath));
        Assert.Equal(content, File.ReadAllText(ConfigPath));
    }

    [Fact]
    public void Load_FileLockedExclusively_ReturnsDefaults_AndKeepsOriginal()
    {
        var content = """{"HighThresholdCelsius":78}""";
        Directory.CreateDirectory(_root);
        File.WriteAllText(ConfigPath, content);

        // FileShare.None 阻断他人读取（Windows 共享语义，同进程也生效）：覆盖 Load 的 IOException 分支。
        using (new FileStream(ConfigPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var cfg = NewStore().Load();

            AssertDefaults(cfg);
        }

        Assert.Equal(content, File.ReadAllText(ConfigPath));
    }
}
