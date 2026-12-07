using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LenovoFanGuard.Core.Control;

namespace LenovoFanGuard.Core.Persistence;

/// <summary>
/// 配置持久化：`%AppData%\LenovoFanGuard\config.json` 读写。
/// 持久化模型直接使用 <see cref="ThermalPolicyConfig"/>，不做镜像 DTO；
/// 枚举以字符串形式落盘，便于手工检查。本类只负责原样存取，不做阈值区间钳制。
/// </summary>
public sealed class JsonConfigStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>默认配置路径：`%AppData%\LenovoFanGuard\config.json`。</summary>
    public static readonly string DefaultConfigPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "LenovoFanGuard",
        "config.json");

    public JsonConfigStore() : this(DefaultConfigPath)
    {
    }

    public JsonConfigStore(string configPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configPath);
        ConfigPath = Path.GetFullPath(configPath);

        // 拒绝目录根（如 "D:\"）：构造器保证 ConfigPath 是绝对文件路径，
        // 因此 Save 中 Path.GetDirectoryName(ConfigPath) 恒非空。
        if (Path.GetFileName(ConfigPath).Length == 0)
        {
            throw new ArgumentException("配置路径必须是文件路径，不能是目录根。", nameof(configPath));
        }
    }

    /// <summary>归一化后的配置绝对路径。</summary>
    public string ConfigPath { get; }

    /// <summary>
    /// 读取配置。文件缺失时返回默认配置且不创建任何文件/目录；文件损坏
    /// （JSON 无效或无法反序列化）或不可读时同样返回默认配置，不删除、不备份原文件。
    /// </summary>
    public ThermalPolicyConfig Load()
    {
        if (!File.Exists(ConfigPath))
        {
            return new ThermalPolicyConfig();
        }

        try
        {
            var json = File.ReadAllText(ConfigPath);
            return JsonSerializer.Deserialize<ThermalPolicyConfig>(json, SerializerOptions)
                   ?? new ThermalPolicyConfig();
        }
        catch (JsonException)
        {
            return new ThermalPolicyConfig();
        }
        catch (IOException)
        {
            return new ThermalPolicyConfig();
        }
        catch (UnauthorizedAccessException)
        {
            return new ThermalPolicyConfig();
        }
    }

    /// <summary>
    /// 保存配置。临时文件与目标文件同目录（同卷），以保证 <see cref="File.Move(string, string, bool)"/>
    /// 的同卷原子替换语义；写入或 Move 失败时异常向调用方抛出（本方法不吞异常），
    /// finally 只负责清理残留临时文件。
    /// </summary>
    public void Save(ThermalPolicyConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        var json = JsonSerializer.Serialize(config, SerializerOptions);
        var directory = Path.GetDirectoryName(ConfigPath)!;
        Directory.CreateDirectory(directory);

        var tempPath = $"{ConfigPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tempPath, ConfigPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }
}
