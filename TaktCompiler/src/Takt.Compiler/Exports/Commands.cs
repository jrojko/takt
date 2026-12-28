using System.Collections.Immutable;

namespace Takt.Compiler.Exports;

/// <summary>
/// Result of a command in the <c>result</c> member of a mailbox (D-090). It says whether the PLC accepted the command and called
/// the setter or method, not what the device did: the state is read from the export root.
/// </summary>
public enum CommandResult : ushort
{
    /// <summary>No command processed since the start of the PLC.</summary>
    None = 0,

    /// <summary>Accepted: the setter or method was called in this cycle.</summary>
    Ok = 1,

    /// <summary><c>rev</c> is not <c>TaktRevision</c> of the running program: the command ids belong to another build.</summary>
    Revision = 2,

    /// <summary>No command with this id, or the command is not offered to this client (web or Home Assistant).</summary>
    Unknown = 3,

    /// <summary>An argument the command needs is not a finite number (not written: still NaN after the previous command).</summary>
    Argument = 4,

    /// <summary>An argument lies outside Min/Max of the property or outside its type.</summary>
    Range = 5,

    /// <summary>An argument of an integer or bool parameter is not a whole number.</summary>
    Value = 6,
}

/// <summary>Kind of the value of a command parameter; a bool is a whole number 0 or 1.</summary>
public enum CommandValueKind
{
    Bool,
    Integer,
    Real,
}

/// <summary>A parameter of a command with its type and the range the PLC accepts (Min/Max of the property, else the range of the type).</summary>
/// <param name="Type">IEC type of the parameter (<c>BOOL</c>, <c>USINT</c>, <c>REAL</c> …).</param>
public sealed record CommandParameter(string Name, string Type, CommandValueKind Kind, double Min, double Max);

/// <summary>
/// A command of one build (D-090): <see cref="Id"/> → instance and its named export member. A <c>[Control]</c> property is written through its setter
/// (one parameter, the new value), a <c>[Command]</c> calls its method with the parameters in order.
/// </summary>
/// <param name="Instance">Instance path as in <c>.pub</c> (<c>House.lights[1]</c>).</param>
/// <param name="Kind"><c>control</c> or <c>command</c>.</param>
/// <param name="Member">The property (control) or method (command) of the device type.</param>
/// <param name="Targets">Clients whose mailbox accepts the command: the selections of the instance.</param>
public sealed record CommandEntry(int Id, string Instance, string Name, string Kind, string Member, ExportTargets Targets,
    ImmutableArray<CommandParameter> Parameters)
{
    /// <summary>D-106: the reason of a command whose variables one write cannot cover.</summary>
    public const string Scattered = "the assigned variables do not lie next to each other";

    /// <summary>D-106: the values the clients write themselves, or default when only the dispatcher can execute the command.</summary>
    public ImmutableArray<IR.IrDirectValue> Direct { get; init; }

    /// <summary>D-106: why the command needs the dispatcher.</summary>
    public string? DispatchReason { get; init; }
}

/// <summary>
/// D-106: a target of a direct write: the symbol of the map, for a value inside a full block (D-091) also its place in the block.
/// The value is a parameter of the command, or a constant as the PLC stores it.
/// </summary>
public sealed record DirectTarget(string Symbol, string Type, int? Offset, int? Bit, string? Parameter, double? Constant);

/// <summary>
/// One dedicated HA slot followed by the configured pool of web slots when those clients have commands.
/// The PLC owns the receipt and lease state. Clients write claim separately and epoch through seq together.
/// </summary>
public static class CommandMailbox
{
    public const string Root = "TaktCommand";

    public const int Protocol = 2, LeaseMilliseconds = 3000, MaxWeb = 6;
    public const string Ack = "ack", Result = "result", Revision = "rev", Command = "cmd", Sequence = "seq";
    public const string HomeAssistant = "ha", Web = "web";
    public const string Boot = "boot", Ticket = "ticket", Owner = "owner", Since = "since", Claim = "claim",
        AckTicket = "ackTicket", AckToken = "ackToken", Epoch = "epoch", Grant = "grant", Token = "token";
    public static readonly ImmutableArray<string> Words =
        [Boot, Ticket, Owner, Since, AckTicket, AckToken, Claim, Epoch, Grant, Token, Revision];

    public static string Argument(int index) => $"arg{index + 1}";

}

/// <summary>Offset is relative to <see cref="CommandMailbox.Root"/>. Member offsets are relative to the start of this mailbox.</summary>
public sealed record MailboxLayout(string Client, int Offset, ImmutableDictionary<string, int> Members);

/// <summary>The command channel of a build: mailboxes with offsets and the command table, for <c>layout.json</c> and the catalog (block 5).</summary>
/// <param name="Arguments">Number of <c>arg</c> members of every mailbox (the most parameters of any command, at least 1).</param>
public sealed record CommandLayout(int Size, int MailboxSize, int Arguments, ImmutableArray<MailboxLayout> Mailboxes,
    ImmutableArray<CommandEntry> Commands)
{
    /// <summary>D-106: targets of the direct commands by command id, in memory order.</summary>
    public ImmutableDictionary<int, ImmutableArray<DirectTarget>> Direct { get; init; } = ImmutableDictionary<int, ImmutableArray<DirectTarget>>.Empty;
}
