using Takt.Syntax.Diagnostics;

namespace Takt.Compiler;

/// <summary>Diagnostics of the semantic phase. Ranges: see docs/diagnostics.md.</summary>
public static class SemanticErrors
{
    public static readonly DiagnosticDescriptor XProTargetLimitation = E("TK9001", "{0} is not supported by the xPRO target");

    private static DiagnosticDescriptor E(string code, string format) => new(code, DiagnosticSeverity.Error, format);

    private static DiagnosticDescriptor W(string code, string format) => new(code, DiagnosticSeverity.Warning, format);

    // --- TK1xxx names and symbols ------------------------------------------------------
    public static readonly DiagnosticDescriptor DuplicateDeclaration = E("TK1001", "'{0}' is already declared in {1}");
    public static readonly DiagnosticDescriptor NameNotFound = E("TK1002", "the name '{0}' does not exist in the current context");
    public static readonly DiagnosticDescriptor TypeNotFound = E("TK1003", "type '{0}' not found");
    public static readonly DiagnosticDescriptor Ambiguous = E("TK1004", "'{0}' is ambiguous: {1}");
    public static readonly DiagnosticDescriptor NamespaceNotFound = E("TK1005", "namespace or IEC library '{0}' not found");
    public static readonly DiagnosticDescriptor WrongSymbolKind = E("TK1006", "'{0}' is a {1}, not a {2}");
    public static readonly DiagnosticDescriptor MemberNotFound = E("TK1007", "'{0}' does not contain a member '{1}'");
    public static readonly DiagnosticDescriptor ReservedName = E("TK1008", "'{0}' is the name of a built-in type and cannot be declared");
    public static readonly DiagnosticDescriptor ExternNotFound = E("TK1009", "extern '{0}' does not match any IEC global variable");
    public static readonly DiagnosticDescriptor NamespaceConflict = E("TK1010", "'{0}' is used both as a namespace and as a declaration");
    public static readonly DiagnosticDescriptor LocalRedeclared = E("TK1011", "a local variable, constant or parameter '{0}' is already defined in this or an enclosing scope");
    public static readonly DiagnosticDescriptor IecTypeNotSupported = E("TK1012", "IEC symbol '{0}' has type '{1}', which Takt 0.2 cannot represent");
    public static readonly DiagnosticDescriptor TypeAliasCycle = E("TK1013", "cyclic dependency on type alias '{0}'");

    // --- TK2xxx types -------------------------------------------------------------------
    public static readonly DiagnosticDescriptor CannotConvert = E("TK2001", "cannot implicitly convert '{0}' to '{1}'");
    public static readonly DiagnosticDescriptor BinaryOperatorTypes = E("TK2002", "operator '{0}' cannot be applied to operands of type '{1}' and '{2}'");
    public static readonly DiagnosticDescriptor UnaryOperatorType = E("TK2003", "operator '{0}' cannot be applied to an operand of type '{1}'");
    public static readonly DiagnosticDescriptor ConstantOutOfRange = E("TK2004", "constant value {0} is out of the range of '{1}'");
    public static readonly DiagnosticDescriptor InterfaceMethodMissing = E("TK2005", "'{0}' does not implement interface method '{1}'");
    public static readonly DiagnosticDescriptor InterfaceSignatureMismatch = E("TK2006", "method '{0}' does not match the signature of interface method '{1}': {2}");
    public static readonly DiagnosticDescriptor NotAnInterface = E("TK2007", "'{0}' is not an interface");
    public static readonly DiagnosticDescriptor NotSupported = E("TK2008", "{0} is not supported in Takt 0.2");
    public static readonly DiagnosticDescriptor InterfaceByValue = E("TK2009", "interface '{0}' can only be used through a 'ref' reference");
    public static readonly DiagnosticDescriptor ProgramAsType = E("TK2010", "program '{0}' cannot be used as a type");
    public static readonly DiagnosticDescriptor InstanceCycle = E("TK2011", "type '{0}' contains itself through {1}; instances must have a finite static size");
    public static readonly DiagnosticDescriptor ArrayLengthRequired = E("TK2012", "array '{0}' needs a length; only reference arrays may infer it from the initializer");
    public static readonly DiagnosticDescriptor ConditionNotBool = E("TK2013", "condition must be of type 'bool', not '{0}'");
    public static readonly DiagnosticDescriptor ComponentCopy = E("TK2014", "instances of '{0}' cannot be copied by assignment");
    public static readonly DiagnosticDescriptor VoidValue = E("TK2015", "{0} has no value (void)");
    public static readonly DiagnosticDescriptor DuplicateInterface = E("TK2016", "interface '{0}' is listed more than once");
    public static readonly DiagnosticDescriptor NotIndexable = E("TK2017", "cannot index a value of type '{0}'");
    public static readonly DiagnosticDescriptor IndexOutOfRange = E("TK2018", "index {0} is outside the bounds of '{1}' ({2})");
    public static readonly DiagnosticDescriptor ForeachMismatch = E("TK2019", "{0}");
    public static readonly DiagnosticDescriptor IndexNotInteger = E("TK2020", "array index must be an integer, not '{0}'");
    public static readonly DiagnosticDescriptor DivisionByZero = E("TK2022", "division by constant zero");
    public static readonly DiagnosticDescriptor CannotConvertExplicit = E("TK2023", "cannot convert '{0}' to '{1}'");
    public static readonly DiagnosticDescriptor UseCastSyntax = E("TK2024", "use '({0})value' for an explicit conversion");
    public static readonly DiagnosticDescriptor EnumUnderlyingType = E("TK2025", "underlying type of enum '{0}' must be an integer type (byte, sbyte, short, ushort, int, uint), not '{1}'");
    public static readonly DiagnosticDescriptor EnumValueOutOfRange = E("TK2026", "value of '{0}.{1}' ({2}) is out of the range of '{3}'");
    public static readonly DiagnosticDescriptor ShiftCount = E("TK2027", "shift count {0} is out of the range 0..31");
    public static readonly DiagnosticDescriptor StringCapacity = E("TK2029", "string capacity must be 1..255, not '{0}' (string[N] is a string of at most N bytes)");
    public static readonly DiagnosticDescriptor StringLiteralEncoding = E("TK2030", "string literal {0}");
    public static readonly DiagnosticDescriptor IndexCount = E("TK2031", "'{0}' has {1} dimension(s), {2} index(es) given");
    public static readonly DiagnosticDescriptor ConditionalTypes = E("TK2032", "the branches of '?:' have no common type: '{0}' and '{1}'");
    public static readonly DiagnosticDescriptor AssertionNotConstant = E("TK2033", "static assertion requires a constant bool expression");
    public static readonly DiagnosticDescriptor AssertionFailed = E("TK2034", "static assertion failed{0}");
    public static readonly DiagnosticDescriptor IntrospectionArgument = E("TK2035", "'{0}' requires {1}");
    public static readonly DiagnosticDescriptor ConstantCycle = E("TK2036", "cyclic dependency on constant '{0}'");
    public static readonly DiagnosticDescriptor ConstantStringTooLong = E("TK2037", "value of constant '{0}' exceeds its string capacity of {1}");
    public static readonly DiagnosticDescriptor ConstantNeedsType = E("TK2038", "constant '{0}' must be accessed through its declaring type '{1}'");
    public static readonly DiagnosticDescriptor StaticIfNotConstant = E("TK2039", "static if requires a constant bool expression");
    public static readonly DiagnosticDescriptor ReadonlyField = E("TK2040", "readonly member '{0}' {1}");
    public static readonly DiagnosticDescriptor StateNeedsInstance = E("TK2041", "'{0}' requires a run-time method of a Takt type or program without [IecExport]");
    public static readonly DiagnosticDescriptor EdgeOperand = E("TK2042", "'{0}' requires one positional bool argument");
    public static readonly DiagnosticDescriptor SampleOperand = E("TK2043", "'{0}' requires one positional scalar or string argument");
    public static readonly DiagnosticDescriptor FirstCycleContext = E("TK2044", "'firstCycle()' requires a run-time value expression in a project with a root program");
    public static readonly DiagnosticDescriptor FirstCycleArguments = E("TK2045", "'firstCycle()' takes no arguments");
    public static readonly DiagnosticDescriptor ArrayCall = E("TK2046", "a bulk array call {0}");
    public static readonly DiagnosticDescriptor AggregateOperand = E("TK2047", "'{0}' {1}");
    public static readonly DiagnosticDescriptor PropertyUse = E("TK2048", "property '{0}' {1}");
    public static readonly DiagnosticDescriptor TimingOperand = E("TK2049", "'{0}' {1}");
    public static readonly DiagnosticDescriptor EventUse = E("TK2050", "{0}");
    public static readonly DiagnosticDescriptor RangeMembershipTypes = E("TK2051", "range membership requires a common ordered type, not '{0}', '{1}' and '{2}'");
    public static readonly DiagnosticDescriptor ReversedRangeMembership = E("TK2052", "the lower bound of a constant range exceeds its upper bound");
    public static readonly DiagnosticDescriptor MembershipValueType = E("TK2053", "membership requires a scalar or string value, not '{0}'");
    public static readonly DiagnosticDescriptor BitRangeReceiver = E("TK2054", "bit ranges require a byte, word or dword receiver, not '{0}'");
    public static readonly DiagnosticDescriptor BitSelectionIndices = E("TK2055", "bit selection requires an integer index or constant integer range bounds");
    public static readonly DiagnosticDescriptor BitIndexBounds = E("TK2056", "bit bounds {0}..{1} must be ordered and within 0..{2} for '{3}'");
    public static readonly DiagnosticDescriptor BitRangeValue = E("TK2057", "bit range assignment requires an integral value within 0..{0}");
    public static readonly DiagnosticDescriptor ParameterDefaultNotAllowed = E("TK2058", "parameter '{0}' must be a scalar or string passed by value to have a default");
    public static readonly DiagnosticDescriptor RequiredAfterOptional = E("TK2059", "required parameter '{0}' must precede parameters with defaults");
    public static readonly DiagnosticDescriptor VarInitializer = E("TK2060", "a 'var' declaration requires an initializer expression with its own type");
    public static readonly DiagnosticDescriptor VarType = E("TK2061", "cannot infer a local value of type '{0}' with 'var'");
    public static readonly DiagnosticDescriptor TypedefUnderlyingType = E("TK2062", "typedef '{0}' requires a built-in numeric or bit-string type, not '{1}'");
    public static readonly DiagnosticDescriptor EnumConstantInitializer = E("TK2063", "enum member '{0}' requires a constant integer or a value of its own enum type");
    public static readonly DiagnosticDescriptor ArrayMembershipOperand = E("TK2064", "array membership requires an addressable array of scalar or string elements, not '{0}'");
    public static readonly DiagnosticDescriptor SwitchExpressionDefault = E("TK2065", "switch expression requires exhaustive patterns or one '_' arm in the last position");
    public static readonly DiagnosticDescriptor SwitchExpressionTypes = E("TK2066", "switch arms need an unambiguous common scalar or string type: {0}");
    public static readonly DiagnosticDescriptor IntegerLimitType = E("TK2067", "'{0}' requires {2} as its first argument, not '{1}'");
    public static readonly DiagnosticDescriptor ClampReversedBounds = E("TK2069", "the lower clamp bound exceeds the upper bound");
    public static readonly DiagnosticDescriptor ArrayDimensionArgument = E("TK2070", "array dimension must be a positional compile-time integer in the range 0..{0}");
    public static readonly DiagnosticDescriptor NegativeStringArgument = E("TK2071", "argument '{0}' of string method '{1}' cannot be negative");
    public static readonly DiagnosticDescriptor InterpolationType = E("TK2072", "a value of type '{0}' cannot be interpolated");
    public static readonly DiagnosticDescriptor InterpolationFormatInvalid = E("TK2073", "format '{0}' is not valid for '{1}' here: F0..F9 formats a float or double, D1..D9 an integer outside JSON");
    public static readonly DiagnosticDescriptor JsonHoleType = E("TK2074", "a value of type '{0}'{1} is not a JSON value: use a string, bool, integer, enum, or a float or double with a format F0..F9");
    public static readonly DiagnosticDescriptor JsonMayNotFit = W("TK2075", "the JSON text may need {0} bytes but the destination holds {1}; a longer message becomes an empty string (use string[N tracked] to detect it)");
    public static readonly DiagnosticDescriptor InterpolationCut = W("TK2076", "the text needs at least {0} bytes but the destination holds {1}; the rest is always cut");
    public static readonly DiagnosticDescriptor ConstantJsonTooLong = E("TK2077", "the constant JSON text has {0} bytes but the destination holds {1}");
    public static readonly DiagnosticDescriptor JsonUsage = E("TK2078", "{0}");
    public static readonly DiagnosticDescriptor JsonTarget = E("TK2079", "'{0}' cannot receive a JSON value: {1}");
    public static readonly DiagnosticDescriptor JsonTypeInvalid = E("TK2080", "type '{0}' has no JSON representation here: {1}");
    public static readonly DiagnosticDescriptor JsonMapping = E("TK2081", "invalid JSON mapping: {0}");
    public static readonly DiagnosticDescriptor JsonPath = E("TK2082", "invalid JSON path \"{0}\": {1}");
    public static readonly DiagnosticDescriptor JsonAttribute = E("TK2083", "attribute [{0}] {1}");
    public static readonly DiagnosticDescriptor ArrayBoundNotConstant = E("TK2084", "an array bound or a string capacity must be a constant integer expression");
    public static readonly DiagnosticDescriptor MultiAssignmentCount = E("TK2085", "a multiple assignment has {0} targets but {1} values");
    public static readonly DiagnosticDescriptor MultiAssignmentTarget = E("TK2086", "a target of a multiple assignment must be a variable, field or element, not a property or a bit selection");
    public static readonly DiagnosticDescriptor AliasTargetInvalid = E("TK2088", "alias '{0}' must name {1}");
    public static readonly DiagnosticDescriptor ReactiveTriggerNotEvent = E("TK2089", "'triggered' requires an event (rising, falling, changed, after, every or repeat of an event), not a level; use rising(...) to react to its edge");
    public static readonly DiagnosticDescriptor ReactiveOperand = E("TK2090", "the operand of '{0}' must be a reactive expression: pulse, delay, blink, hold, repeat, then, rising, falling, changed, after or every");
    public static readonly DiagnosticDescriptor ReactiveNestedModifier = E("TK2091", "'triggered', 'until' and 'while' cannot be used inside the operand of another reactive expression");
    public static readonly DiagnosticDescriptor ReactiveTriggeredWhile = E("TK2092", "'triggered' and 'while' cannot be combined");
    public static readonly DiagnosticDescriptor ReactiveModifierOrder = E("TK2093", "'{0}' is repeated or out of order; write at most one 'triggered', 'until' and 'while', in this order");
    public static readonly DiagnosticDescriptor RepeatFiniteSource = E("TK2094", "the source of 'repeat' cannot be pulse, delay, repeat or a finite 'then': a finished source never produces again");
    public static readonly DiagnosticDescriptor RepeatCount = E("TK2095", "the count of 'repeat' must be a constant integer in the range 0..2147483647");
    public static readonly DiagnosticDescriptor OnRepeatLevel = E("TK2096", "'on repeat' requires an event source; use 'if' or rising(...) for a level source");
    public static readonly DiagnosticDescriptor ReactiveRunsOnce = W("TK2097", "this finite reactive expression has no 'triggered' or 'while': it runs only once per instance, from the first time this code is reached");
    public static readonly DiagnosticDescriptor ReactiveInLoop = W("TK2098", "a reactive expression in a loop shares one state among all iterations");
    public static readonly DiagnosticDescriptor SignalUsage = E("TK2100", "invalid use of 'signal': {0}");
    public static readonly DiagnosticDescriptor InterfaceEventMissing = E("TK2101", "'{0}' does not implement interface event '{1}'");
    public static readonly DiagnosticDescriptor InterfaceEventMismatch = E("TK2102", "event '{0}' does not match interface event '{1}': {2}");
    public static readonly DiagnosticDescriptor AggregateContract = E("TK2103", "[Aggregate] on '{0}' {1}");
    public static readonly DiagnosticDescriptor GroupContract = E("TK2104", "'{0}' cannot be used as one '{1}': {2}");
    public static readonly DiagnosticDescriptor GroupEmpty = E("TK2105", "the empty group '{0}' cannot be used as one '{1}': '{2}' aggregates with '{3}', which has no value for no elements");
    public static readonly DiagnosticDescriptor ConstArrayLength = E("TK2107", "constant array '{0}' has {1} value(s), its length is {2}");
    public static readonly DiagnosticDescriptor ConstArrayUse = E("TK2108", "constant array '{0}' is data in code memory: {1}");
    public static readonly DiagnosticDescriptor CalendarArguments = E("TK2109", "'{0}' takes one argument (a conversion) or {1}, all positional");
    public static readonly DiagnosticDescriptor CycleContext = E("TK2110", "'{0}' requires a run-time value expression{1}");
    public static readonly DiagnosticDescriptor TaskUse = E("TK2111", "{0}");
    public static readonly DiagnosticDescriptor ChainedAssignment = E("TK2112", "invalid chained assignment: {0}");
    public static readonly DiagnosticDescriptor TypeDependsOnItself = E("TK2113", "the type of {0} '{1}' depends on itself (through the bound of an array or a string capacity)");
    public static readonly DiagnosticDescriptor ProgramReferenceInitializer = E("TK2106", "reference member '{0}' cannot have this initializer: {1}");
    public static readonly DiagnosticDescriptor ThenOperandNotFinite = E("TK2099", "every operand of 'then' except the last must finish by itself: pulse, delay, repeat or a finite 'then'");
    public static readonly DiagnosticDescriptor MultiAssignmentDuplicate = E("TK2087", "'{0}' is assigned twice in one multiple assignment");
    public static readonly DiagnosticDescriptor StructMember = E("TK2028", "{0} cannot be a member of struct '{1}'");

    // --- TK3xxx bindings and initialization ----------------------------------------------
    public static readonly DiagnosticDescriptor UnboundReference = E("TK3001", "reference '{0}' of '{1}' must be bound in the initializer of '{2}'");
    public static readonly DiagnosticDescriptor BindingNeedsSymbol = E("TK3002", "'{0}' must be bound to a named variable, member or instance, not to an expression");
    public static readonly DiagnosticDescriptor NotWritable = E("TK3003", "'{0}' is read-only and cannot be bound to '{1}' reference '{2}'");
    public static readonly DiagnosticDescriptor BindingTypeMismatch = E("TK3004", "reference '{0}' of type '{1}' cannot be bound to '{2}' of type '{3}'");
    public static readonly DiagnosticDescriptor DuplicateMemberInit = E("TK3005", "member '{0}' is initialized more than once");
    public static readonly DiagnosticDescriptor NoMemberToInit = E("TK3006", "'{0}' has no member '{1}'");
    public static readonly DiagnosticDescriptor NotConstant = E("TK3007", "initial value of '{0}' must be a constant expression");
    public static readonly DiagnosticDescriptor ArrayInitLength = E("TK3008", "array initializer has {0} element(s), '{1}' has length {2}");
    public static readonly DiagnosticDescriptor BindingOrder = E("TK3009", "binding uses {0}, which is declared later; declare {1} first");
    public static readonly DiagnosticDescriptor ReferenceArrayInit = E("TK3010", "reference array '{0}' must be initialized with an array of references, e.g. [&a, &b]");
    public static readonly DiagnosticDescriptor AddressOfMisuse = E("TK3011", "{0}");
    public static readonly DiagnosticDescriptor ObjectInitOnNonComponent = E("TK3012", "an object initializer can only initialize an instance of a type, not '{0}'");
    public static readonly DiagnosticDescriptor RefLocalInit = E("TK3013", "reference variable '{0}' must be initialized with a variable it refers to");
    public static readonly DiagnosticDescriptor AssignReadOnly = E("TK3014", "cannot assign to '{0}': {1}");
    public static readonly DiagnosticDescriptor NotAssignable = E("TK3015", "the left-hand side of an assignment must be a variable, member or array element");

    // --- TK4xxx control flow and calls -----------------------------------------------------
    public static readonly DiagnosticDescriptor NotAllPathsReturn = E("TK4001", "not all code paths of '{0}' return a value");
    public static readonly DiagnosticDescriptor ReturnMismatch = E("TK4002", "{0}");
    public static readonly DiagnosticDescriptor JumpOutsideTarget = E("TK4003", "'{0}' can only be used inside {1}");
    public static readonly DiagnosticDescriptor InvalidStatement = E("TK4004", "only an assignment, increment, decrement or a call can be used as a statement");
    public static readonly DiagnosticDescriptor AssignmentInExpression = E("TK4005", "an assignment can only be used as a statement (design decision D-009)");
    public static readonly DiagnosticDescriptor ArgumentCount = E("TK4006", "'{0}' takes {1} argument(s), {2} given");
    public static readonly DiagnosticDescriptor ArgumentMode = E("TK4007", "argument for parameter '{0}' must be passed {1}");
    public static readonly DiagnosticDescriptor NotCallable = E("TK4008", "'{0}' is not a method or function");
    public static readonly DiagnosticDescriptor Recursion = E("TK4009", "recursion is not allowed: {0}");
    public static readonly DiagnosticDescriptor CallDepth = E("TK4010", "call depth {0} exceeds the limit {1} of target {2}: {3}");
    public static readonly DiagnosticDescriptor ProgramCount = E("TK4011", "{0}");
    public static readonly DiagnosticDescriptor ProgramEntry = E("TK4012", "implicit entry 'Takt' in program '{0}' must be declared as 'void Takt()' without parameters");
    public static readonly DiagnosticDescriptor ProgramPorts = E("TK4013", "program '{0}' cannot declare reference member '{1}': nothing can bind it (only a 'ref' member of an interface type can be bound by its own initializer)");
    public static readonly DiagnosticDescriptor FbCallArguments = E("TK4014", "{0}");
    public static readonly DiagnosticDescriptor NamedArgument = E("TK4015", "{0}");
    public static readonly DiagnosticDescriptor RefArgumentNotVariable = E("TK4016", "a '{0}' argument must be a writable variable");
    public static readonly DiagnosticDescriptor CallDepthFromSt = W("TK4018", "[IecExport] type '{0}': called from an ST program, the call depth is at least {1} (limit {2} of target {3}); Takt does not know how deep the ST code calls it (D-057)");
    public static readonly DiagnosticDescriptor CallDepthUnknown = W("TK4017", "call depth of IEC function blocks is unknown; the computed depth {0} counts each IEC call as one level");
    public static readonly DiagnosticDescriptor MissingRequiredArgument = E("TK4019", "'{0}' requires an argument for parameter '{1}'");
    public static readonly DiagnosticDescriptor OutDeclarationContext = E("TK4020", "a declaration in an 'out' argument requires a standalone Takt call or a call that is the condition of an 'if' or an operand of its '&&' chain");
    public static readonly DiagnosticDescriptor SwitchSelector = E("TK4021", "switch selector must be scalar, not '{0}'");
    public static readonly DiagnosticDescriptor SwitchCaseConstant = E("TK4022", "case label must be a compile-time constant");
    public static readonly DiagnosticDescriptor SwitchDuplicateCase = E("TK4023", "duplicate case value");
    public static readonly DiagnosticDescriptor SwitchDuplicateDefault = E("TK4024", "switch can have only one default label");
    public static readonly DiagnosticDescriptor SwitchMissingExit = E("TK4025", "switch section can reach its end without an explicit exit");
    public static readonly DiagnosticDescriptor NoBreakPlacement = E("TK4026", "'nobreak' must be the last top-level statement of a switch section followed by another section");
    public static readonly DiagnosticDescriptor DependencyOpaque = W("TK4027", "synchronous dependency analysis is incomplete: '{0}' may execute unknown code");
    public static readonly DiagnosticDescriptor ProcessAssignment = E("TK4028", "{0}");

    // --- TK5xxx attributes and exports ------------------------------------------------------
    public static readonly DiagnosticDescriptor UnknownAttribute = E("TK5001", "unknown attribute '{0}'");
    public static readonly DiagnosticDescriptor AttributeTarget = E("TK5002", "attribute '{0}' is not valid on {1}");
    public static readonly DiagnosticDescriptor IecExportEntry = E("TK5003", "[IecExport] type '{0}' must declare 'void Takt()' without parameters");
    public static readonly DiagnosticDescriptor IecExportMember = E("TK5004", "[IecExport] type '{0}': {1}");
    public static readonly DiagnosticDescriptor IecNameCollision = E("TK5005", "external IEC name '{0}' collides with '{1}' (IEC names are case-insensitive)");
    public static readonly DiagnosticDescriptor PublicNameCollision = E("TK5006", "PUBLIC name '{0}' collides with '{1}' (PLC symbols are case-insensitive)");
    public static readonly DiagnosticDescriptor AttributeArgumentError = E("TK5007", "attribute '{0}': {1}");
    public static readonly DiagnosticDescriptor PublicTarget = E("TK5009", "[{0}] can only mark a data member or global of a built-in type or string[N], not '{1}'");
    public static readonly DiagnosticDescriptor HaEntityIdCollision = E("TK5010", "Home Assistant entity id '{0}' of '{1}' is already used by '{2}'");
    public static readonly DiagnosticDescriptor HaTarget = E("TK5011", "[{0}] {1}");
    // TK5012 is reported by `takt build` (web view, D-041); TK5013–TK5016: device types and their export (D-088)
    public static readonly DiagnosticDescriptor DeviceTypeError = E("TK5013", "device type '{0}': {1}");
    public static readonly DiagnosticDescriptor DeviceMemberError = E("TK5014", "export member '{0}' of '{1}': {2}");
    public static readonly DiagnosticDescriptor DeviceRangeError = E("TK5015", "property '{0}' of '{1}': {2}");
    public static readonly DiagnosticDescriptor DeviceInstanceError = E("TK5016", "exported instance '{0}': {1}");
    // TK5017: segment names against the "export" section of the project (D-089); TK5018 (layout limits) is reported by `takt build`
    public static readonly DiagnosticDescriptor ExportSegmentUnknown = E("TK5017", "unknown export segment '{0}' (segments of the project: {1})");
}
