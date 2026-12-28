namespace Mosaic.Client;

/// <summary>Error codes of the protocol and of the client.</summary>
public static class ErrorCodes
{
    public const int ParseError = -32700, InvalidRequest = -32600, MethodNotFound = -32601, InvalidParams = -32602, InternalError = -32603;
    public const int Busy = 1001, StaleProject = 1002, NotFound = 1003, Unsupported = 1004, InteractionRequired = 1005, GroupOpen = 1006,
        NoProject = 1007, Closing = 1008, PermissionDenied = 1009, ProtocolMismatch = 1010, OnlineChangeUnavailable = 1011,
        ProgramNameMismatch = 1012;

    // client side (not sent by the Bridge)
    public const int InstanceNotFound = 2001, InstanceAmbiguous = 2002, ConnectionFailed = 2003, Timeout = 2004, ConnectionLost = 2005;

    public static string Name(int code) => code switch
    {
        ParseError => "ParseError",
        InvalidRequest => "InvalidRequest",
        MethodNotFound => "MethodNotFound",
        InvalidParams => "InvalidParams",
        InternalError => "InternalError",
        Busy => "Busy",
        StaleProject => "StaleProject",
        NotFound => "NotFound",
        Unsupported => "Unsupported",
        InteractionRequired => "InteractionRequired",
        GroupOpen => "GroupOpen",
        NoProject => "NoProject",
        Closing => "Closing",
        PermissionDenied => "PermissionDenied",
        ProtocolMismatch => "ProtocolMismatch",
        OnlineChangeUnavailable => "OnlineChangeUnavailable",
        ProgramNameMismatch => "ProgramNameMismatch",
        InstanceNotFound => "InstanceNotFound",
        InstanceAmbiguous => "InstanceAmbiguous",
        ConnectionFailed => "ConnectionFailed",
        Timeout => "Timeout",
        ConnectionLost => "ConnectionLost",
        _ => "Error",
    };
}

/// <summary>An error reported by the Bridge or by the client (discovery, connection).</summary>
public sealed class MosaicException : Exception
{
    public MosaicException(int code, string message, string? reason = null, object? data = null, Exception? inner = null)
        : base(message, inner)
    {
        Code = code;
        Reason = reason;
        Data2 = data;
    }

    public int Code { get; }
    public string Name => ErrorCodes.Name(Code);
    public string? Reason { get; }

    /// <summary>Additional structured data (e.g. candidate instances for InstanceAmbiguous).</summary>
    public object? Data2 { get; }

    public ErrorInfo ToInfo() => new() { Code = Code, Name = Name, Message = Message, Reason = Reason };
}
