using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace AutoLoginNet.Configuration.Yaml;

/// <summary>YAML 读写器的统一配置：camelCase 命名、缩进序列、忽略多余字段。</summary>
internal static class YamlSerializerFactory
{
    /// <summary>创建写文件的序列化器。</summary>
    public static ISerializer CreateSerializer() => new SerializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .WithIndentedSequences()
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull)
        .Build();

    /// <summary>创建读文件的解析器：未知字段忽略，便于后续版本增删配置项。</summary>
    public static IDeserializer CreateDeserializer() => new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .IgnoreUnmatchedProperties()
        .Build();
}
