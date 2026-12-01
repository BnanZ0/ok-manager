using System.Text.Json.Serialization;

namespace ScriptManager.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum EmulatorType
{
    MuMu,
    LDPlayer,
    Nox,
    MEmu,
    BlueStacks
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum EmulatorInstanceStatus
{
    Offline,
    Starting,
    Online,
    Stopping,
    Unknown,
    Error
}

public sealed record DetectedEmulator(
    string Id,
    EmulatorType Type,
    string BrandName,
    string ManagerPath,
    string? Version = null)
{
    public bool SupportsInstanceControl => Type is EmulatorType.MuMu or EmulatorType.LDPlayer;
}

public sealed record EmulatorInstanceInfo(
    string EmulatorId,
    EmulatorType Type,
    string BrandName,
    string ManagerPath,
    string Index,
    string Name,
    EmulatorInstanceStatus Status,
    string AdbAddress,
    int? Width = null,
    int? Height = null)
{
    public string InstanceKey => $"{EmulatorId}::{Index}";
}
