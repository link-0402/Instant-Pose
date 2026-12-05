namespace Dalamud.Configuration;

/// <summary>A stand-in for Dalamud's interface of the same name, so the offline tests compile the plugin's <c>Configuration.cs</c>.</summary>
public interface IPluginConfiguration
{
    int Version { get; set; }
}
