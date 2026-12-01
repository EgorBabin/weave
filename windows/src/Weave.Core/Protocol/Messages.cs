namespace Weave.Core.Protocol;

public static class MessageTypes
{
    public const string Hello = "hello";
    public const string Error = "error";
    public const string PairRequest = "pair.request";
    public const string PairAccept = "pair.accept";
    public const string PairReject = "pair.reject";
    public const string Unpair = "device.unpair";
}

public static class CloseCodes
{
    public const int NotPaired = 4001;
    public const int UnsupportedVersion = 4002;
    public const int Replaced = 4003;
    public const int Unpaired = 4004;
}

public sealed record HelloBody(
    string DeviceId,
    string Name,
    string Platform,
    string AppVersion,
    int Protocol,
    IReadOnlyList<string> Capabilities);

public sealed record PairRequestBody(
    string DeviceId,
    string Name,
    string? Model,
    string Platform,
    string? OsVersion,
    string AppVersion,
    string Proof);

public sealed record PairAcceptBody(
    string DeviceId,
    string Name,
    string Platform,
    string AppVersion,
    string Proof);

public sealed record PairRejectBody(string Reason);

public sealed record ErrorBody(string Code, string? Message = null);

public sealed record EmptyBody;
