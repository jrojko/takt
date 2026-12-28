// Takt 0.2-draft, combined ANTLR4 grammar: syntax only, not semantic validation.
// CASE RULES: Keywords are lowercase and case-sensitive. Identifier matches
// [a-zA-Z_] [a-zA-Z_0-9]* and retains its original case. ANTLR's literal lexer
// rules are intentionally case-sensitive; do not enable a case-insensitive lexer.
// The parser DOES NOT normalize imported IEC names or validate case-insensitive
// IEC/PUBLIC/PUBLIC_API export collisions: these belong to semantic analysis.
// Exact spelling Takt() as program/IEC entry method is also a semantic rule.
// Revision r1: fixes
// marked "r1" below; the accepted language is otherwise unchanged.
grammar Takt;

@parser::members {
// After a named type, tokens that can continue a grouped expression are not cast lookahead.
// For a negative operand write (UserType)(-x); a built-in keyword is always unambiguous.
private bool IsNamedCastAhead()
{
    int i = 2;
    if (TokenStream.LT(i++).Type != Identifier) return false;
    while (TokenStream.LT(i).Type == DOT && TokenStream.LT(i + 1).Type == Identifier) i += 2;
    if (TokenStream.LT(i++).Type != RPAREN) return false;
    return TokenStream.LT(i).Type is Identifier or LPAREN or NOT or TILDE or TRUE or FALSE
        or TimeLiteral or RealLiteral or IntegerLiteral or HexLiteral or BinaryLiteral or OctalLiteral
        or StringLiteral or RawStringLiteral or DateLiteral or TodLiteral or DtLiteral
        or InterpolatedString or InterpolatedRawString;
}

/// <summary>Encoding prefixes are immediately adjacent to their literal.</summary>
private bool AdjacentStringPrefix()
{
    var word = TokenStream.LT(1);
    var next = TokenStream.LT(2);
    return word.Type == Identifier && word.StopIndex + 1 == next.StartIndex;
}

/// <summary>Whether bracketed attribute sections are followed by an event or event handler declaration.</summary>
private bool AttributedEventAhead()
{
    var at = 1;
    while (TokenStream.LT(at).Type == LBRACK)
    {
        var depth = 0;
        do
        {
            var type = TokenStream.LT(at++).Type;
            if (type == LBRACK) depth++;
            else if (type == RBRACK) depth--;
            else if (type == TokenConstants.EOF) return false;
        } while (depth > 0);
    }

    if (at == 1) return false;
    var word = TokenStream.LT(at).Text;
    var second = TokenStream.LT(at + 2).Type;
    return word == "event" || word == "on" && (second == DOT || second == LBRACK);
}
}

compilationUnit
    : (usingDirective | namespaceDeclaration | declaration)* EOF
    ;
usingDirective
    : USING qualifiedName SEMI
    ;
namespaceDeclaration
    : NAMESPACE qualifiedName LBRACE (usingDirective | declaration)* RBRACE
    ;
declaration
    : attributeSection* (typeDeclaration | interfaceDeclaration | programDeclaration
      | functionDeclaration | globalDeclaration | externDeclaration | enumDeclaration | structDeclaration)
    | staticAssertion
    | constantDeclaration
    | typeAliasDeclaration
    | nominalTypeDeclaration
    ;
// L38: an alias of a type (top level) or of a static path to a variable, field, bit or element; a target that reads
// like a type name is classified by what its names refer to
typeAliasDeclaration
    : {CurrentToken.Text == "alias"}? Identifier Identifier ASSIGN aliasTarget SEMI
    ;
aliasTarget
    : typeName
    | conditionalExpression
    ;
nominalTypeDeclaration
    : {CurrentToken.Text == "typedef"}? Identifier typeName Identifier SEMI
    ;
typeDeclaration
    : TYPE Identifier (COLON qualifiedName (COMMA qualifiedName)* COMMA?)?
      LBRACE typeMember* RBRACE
    ;
interfaceDeclaration
    : INTERFACE Identifier LBRACE interfaceMember* RBRACE
    ;
programDeclaration
    : PROGRAM Identifier? LBRACE typeMember* RBRACE
    ;
// D-049: data structure; the members are parsed like type members, semantics allows data members only.
structDeclaration
    : STRUCT Identifier LBRACE typeMember* RBRACE
    ;
enumDeclaration
    : ENUM Identifier (COLON typeName)? LBRACE enumItem (COMMA enumItem)* COMMA? RBRACE
    ;
enumItem
    : Identifier (ASSIGN expression)?
    ;
// P05: attributes of events, handlers and interface methods are parsed only to be reported by the semantics
typeMember
    : typeAliasDeclaration
    | {AttributedEventAhead()}? attributeSection+ (eventDeclaration | eventHandlerDeclaration)
    | eventDeclaration
    | eventHandlerDeclaration
    | attributeSection* (portDeclaration | propertyDeclaration | fieldDeclaration | methodDeclaration)
    | staticAssertion
    | constantDeclaration
    | lifecycleHandler
    ;
constantDeclaration
    : {CurrentToken.Text == "const"}? Identifier typeName Identifier ASSIGN (arrayInitializer | expression) SEMI
    ;
// A15: only 'ref' members of the root program may have a declaration initializer (checked by semantics).
// In a component instance initializer, `in` ports also accept ordinary value expressions; `out`/`ref`
// bindings still require addressable targets. The shared initializer grammar is intentionally unchanged.
portDeclaration
    : (IN | OUT | REF) typeName Identifier (ASSIGN initializer)? SEMI
    ;
fieldDeclaration
    : readonlyModifier? typeName variableDeclarator (COMMA variableDeclarator)* SEMI
    ;
readonlyModifier
    : {CurrentToken.Text == "readonly"}? Identifier
    ;
methodDeclaration
    : resultType Identifier LPAREN parameterList? RPAREN block
    ;
// Properties are syntactic members; component/program legality is semantic.
// `get` and `set` remain contextual identifiers rather than reserved keywords.
propertyDeclaration
    : typeName Identifier FATARROW expression SEMI
    | typeName Identifier LBRACE propertyAccessor+ RBRACE
    ;
propertyAccessor
    : {CurrentToken.Text == "get" || CurrentToken.Text == "set"}? Identifier
      (FATARROW expression SEMI | block)
    ;
lifecycleHandler
    : {CurrentToken.Text == "on" && (TokenStream.LT(2).Text == "startup" ||
      TokenStream.LT(2).Text == "cycleStart" || TokenStream.LT(2).Text == "cycleEnd")}? Identifier Identifier block
    ;
// Events are contextual members. A leading bool before the event name makes the event consumable.
eventDeclaration
    : {CurrentToken.Text == "event"}? Identifier eventResultType? Identifier
      (LPAREN parameterList? RPAREN)? SEMI
    ;
eventResultType
    : VOID
    | BOOL
    ;
// Event handlers bind an event on a statically identified component path.
eventHandlerDeclaration
    : {CurrentToken.Text == "on" && (TokenStream.LT(3).Type == DOT || TokenStream.LT(3).Type == LBRACK)}?
      Identifier eventSource DOT Identifier (LPAREN parameterList? RPAREN)? handlerBody
    ;
eventSource
    : Identifier eventSourceStep*
    ;
eventSourceStep
    : DOT Identifier
    | LBRACK expression (COMMA expression)* COMMA? RBRACK
    // A17: a group subscription names the index of the source element: on lights[int i].Changed
    | LBRACK typeName Identifier RBRACK
    ;
handlerBody
    : block
    | statement
    ;
// E06: an interface lists methods and events; attributes of events are parsed only to be reported (P05)
interfaceMember
    : {AttributedEventAhead()}? attributeSection+ eventDeclaration
    | eventDeclaration
    | interfaceMethod
    ;
interfaceMethod
    : attributeSection* resultType Identifier LPAREN parameterList? RPAREN SEMI
    ;
functionDeclaration
    : resultType Identifier LPAREN parameterList? RPAREN block
    ;
globalDeclaration
    : GLOBAL RETAIN? typeName variableDeclarator (COMMA variableDeclarator)* SEMI
    ;
externDeclaration
    : EXTERN typeName Identifier SEMI
    ;
attributeSection
    : LBRACK attribute (COMMA attribute)* COMMA? RBRACK
    ;
attribute
    : qualifiedName (LPAREN attributeArguments? RPAREN)?
    ;
attributeArguments
    : attributeArgument (COMMA attributeArgument)* COMMA?
    ;
// r1: attribute arguments use logicalOrExpression, not expression; expression
// contains assignment, so `Name = "x"` was ambiguous between both alternatives.
attributeArgument
    : Identifier ASSIGN logicalOrExpression
    | logicalOrExpression
    ;
parameterList
    : parameter (COMMA parameter)* COMMA?
    ;
parameter
    : (IN | OUT | REF)? typeName Identifier (ASSIGN expression)?
    ;
resultType
    : VOID | typeName
    ;
// D-051: a second pair of brackets only for arrays of strings: string[20][5] = 5 strings of at most 20 characters
// D-054: an array dimension is a length (int[5] = 0..4) or bounds (int[1..5], int[-2..2]); several dimensions are
// separated by commas (int[3, 4], int[1..3, 1..4]).
typeName
    : (qualifiedName | builtinType) (LBRACK (arrayDimensions (COMMA | {CurrentToken.Text == "tracked"}? Identifier)?)? RBRACK (LBRACK (arrayDimensions COMMA?)? RBRACK)?)?
    ;
arrayDimensions
    : arrayDimension (COMMA arrayDimension)*
    ;
arrayDimension
    : arrayBound (DOTDOT arrayBound)?
    ;
// L37: a bound (and the capacity of string[N]) is a constant integer expression
arrayBound
    : conditionalExpression
    ;
qualifiedName
    : Identifier (DOT Identifier)*
    ;
initializer
    : objectInitializer
    | arrayInitializer
    | expression
    ;
// D-099: an attribute section before a component instance initializer exposes that instance (array element or nested field).
objectInitializer
    : attributeSection* LBRACE (memberInitializer (COMMA memberInitializer)* COMMA?)? RBRACE
    ;
memberInitializer
    : Identifier ASSIGN initializer
    ;
arrayInitializer
    : LBRACK (initializer (COMMA initializer)* COMMA?)? RBRACK
    ;
// Prefer contextual declarations to the general statement rule, which also starts with identifiers.
block
    : LBRACE blockItem* RBRACE
    ;
blockItem
    : constantDeclaration | staticAssertion | typeAliasDeclaration | statement
    ;
// Contextual spelling preserves identifiers named static or assert.
staticAssertion
    : {CurrentToken.Text == "static" && TokenStream.LT(2).Text == "assert"}?
      Identifier Identifier LPAREN expression (COMMA (StringLiteral | RawStringLiteral))? COMMA? RPAREN SEMI
    ;
statement
    : block
    | variableStatement
    | onTriggerStatement
    | emitStatement
    | noBreakStatement
    | multiAssignmentStatement
    | expressionStatement
    | ifStatement
    | switchStatement
    | staticIfStatement
    | onceStatement
    | whileStatement
    | doWhileStatement
    | forStatement
    | foreachStatement
    | returnStatement
    | BREAK SEMI
    | CONTINUE SEMI
    ;
variableStatement
    : variableInitializer SEMI
    ;
variableInitializer
    : REF? typeName variableDeclarator (COMMA variableDeclarator)*
    ;
variableDeclarator
    : Identifier (ASSIGN initializer)?
    ;
expressionStatement
    : expression SEMI
    ;
// L53: (a, b) = (b, a); - target addresses, then all values, then the stores, each from left to right
multiAssignmentStatement
    : LPAREN targets+=expression (COMMA targets+=expression)+ COMMA? RPAREN ASSIGN
      LPAREN values+=expression (COMMA values+=expression)+ COMMA? RPAREN SEMI
    ;
ifStatement
    : IF LPAREN expression RPAREN statement (ELSE statement)?
    ;
switchStatement
    : {CurrentToken.Text == "switch"}? Identifier LPAREN expression RPAREN LBRACE switchLabelBody* RBRACE
    ;
switchLabelBody
    : switchLabel blockItem*
    ;
switchLabel
    : {CurrentToken.Text == "case"}? Identifier expression COLON
    | {CurrentToken.Text == "default"}? Identifier COLON
    ;
noBreakStatement
    : {CurrentToken.Text == "nobreak"}? Identifier SEMI
    ;
staticIfStatement
    : {CurrentToken.Text == "static"}? Identifier ifStatement
    ;
onceStatement
    : {CurrentToken.Text == "once"}? Identifier block
    ;
whileStatement
    : WHILE LPAREN expression RPAREN statement
    ;
doWhileStatement
    : DO statement WHILE LPAREN expression RPAREN SEMI
    ;
forStatement
    : FOR LPAREN (variableInitializer | expressionList)? SEMI
      expression? SEMI expressionList? RPAREN statement
    ;
foreachStatement
    : FOREACH LPAREN REF? typeName Identifier IN expression RPAREN statement
    ;
onTriggerStatement
    : {CurrentToken.Text == "on"}? Identifier triggerName LPAREN argumentList? RPAREN statement
    ;
emitStatement
    : emitExpression SEMI
    ;
emitExpression
    : {CurrentToken.Text == "emit"}? Identifier Identifier LPAREN argumentList? RPAREN
    ;
triggerName
    : {CurrentToken.Text == "after" || CurrentToken.Text == "every" || CurrentToken.Text == "rising" ||
      CurrentToken.Text == "falling" || CurrentToken.Text == "changed" || CurrentToken.Text == "repeat"}? Identifier
    ;
returnStatement
    : RETURN expression? SEMI
    ;
expressionList
    : expression (COMMA expression)* COMMA?
    ;
expression
    : assignmentExpression
    ;
assignmentExpression
    : conditionalExpression ((ASSIGN | PLUS_ASSIGN | MINUS_ASSIGN | STAR_ASSIGN | SLASH_ASSIGN | PERCENT_ASSIGN | SHL_ASSIGN | SHR_ASSIGN | PIPE_ASSIGN | AMP_ASSIGN | CARET_ASSIGN) assignmentExpression
      | thenOperand+ reactiveModifier* | reactiveModifier+)?
    ;
// R20: a then b - the operands bind weaker than every operator and stronger than the modifiers
thenOperand
    : {CurrentToken.Text == "then"}? Identifier conditionalExpression
    ;
// R17-R19: modifiers of a reactive expression bind weaker than every operator; their order and number are semantic
reactiveModifier
    : {CurrentToken.Text == "triggered"}? Identifier conditionalExpression
    | {CurrentToken.Text == "until"}? Identifier conditionalExpression
    | WHILE conditionalExpression
    ;
// D-055: c ? a : b, right-associative, below || (C#)
conditionalExpression
    : logicalOrExpression (QUESTION conditionalExpression COLON conditionalExpression)?
    ;
logicalOrExpression
    : logicalAndExpression (OR_OR logicalAndExpression)*
    ;
logicalAndExpression
    : bitwiseOrExpression (AND_AND bitwiseOrExpression)*
    ;
// D-048: bitwise operators with the precedence of C#: | < ^ < & < equality < relational < shift < additive.
bitwiseOrExpression
    : bitwiseXorExpression (PIPE bitwiseXorExpression)*
    ;
bitwiseXorExpression
    : bitwiseAndExpression (CARET bitwiseAndExpression)*
    ;
bitwiseAndExpression
    : equalityExpression (AMP equalityExpression)*
    ;
equalityExpression
    : relationalExpression ((EQ | NE) relationalExpression)*
    ;
relationalExpression
    : shiftExpression comparisonTail? (implementsSuffix comparisonTail?)* membershipSuffix?
    ;
comparisonTail
    : (comparisonOperator shiftExpression)+
    ;
comparisonOperator
    : LT | LE | GT | GE
    ;
implementsSuffix
    : {CurrentToken.Text == "implements"}? Identifier (qualifiedName | builtinType)
    ;
membershipSuffix
    : IN (shiftExpression (DOTDOT shiftExpression)? | LBRACK (expression (COMMA expression)* COMMA?)? RBRACK)
    ;
shiftExpression
    : additiveExpression ((SHL | SHR) additiveExpression)*
    ;
additiveExpression
    : multiplicativeExpression ((PLUS | MINUS) multiplicativeExpression)*
    ;
multiplicativeExpression
    : switchExpression ((STAR | SLASH | PERCENT) switchExpression)*
    ;
switchExpression
    : unaryExpression switchExpressionSuffix*
    ;
switchExpressionSuffix
    : {CurrentToken.Text == "switch"}? Identifier LBRACE (switchArm (COMMA switchArm)* COMMA?)? RBRACE
    ;
switchArm
    : switchPattern FATARROW expression
    ;
switchPattern
    : {CurrentToken.Text == "_" && TokenStream.LT(2).Type == FATARROW}? Identifier
    | comparisonOperator expression
    | expression
    ;
unaryExpression
    : LPAREN builtinType RPAREN unaryExpression
    | {IsNamedCastAhead()}? LPAREN qualifiedName RPAREN unaryExpression
    | (NOT | PLUS | MINUS | AMP | TILDE | INCREMENT | DECREMENT) unaryExpression
    | postfixExpression
    ;
postfixExpression
    : primaryExpression (DOT Identifier | LBRACK expression (DOTDOT expression | (COMMA expression)* COMMA?) RBRACK | LPAREN argumentList? RPAREN)* (INCREMENT | DECREMENT)?
    ;
argumentList
    : argument (COMMA argument)* COMMA?
    ;
argument
    : Identifier COLON REF? expression   // Takt / IEC named call: name: value (name: ref variable for an IEC VAR_IN_OUT, D-071)
    | OUT (typeName Identifier | expression)
    | REF expression
    | jsonMapping
    | expression
    ;
// J01: the static description of a JSON document, accepted only by json.parse. Keys are string literals; `count: out n`
// (J05) gives the number of elements of the preceding array.
jsonMapping
    : LBRACE (jsonEntry (COMMA jsonEntry)* COMMA?)? RBRACE
    ;
jsonEntry
    : StringLiteral QUESTION? COLON (jsonMapping | OUT postfixExpression (ASSIGN conditionalExpression)? jsonCount?)
    ;
jsonCount
    : COMMA {CurrentToken.Text == "count"}? Identifier COLON OUT postfixExpression
    ;
primaryExpression
    : emitExpression
    | builtinType
    | Identifier
    | literal
    | LPAREN expression RPAREN
    ;
literal
    : TRUE | FALSE | TimeLiteral | RealLiteral | IntegerLiteral | HexLiteral | BinaryLiteral | OctalLiteral | StringLiteral
    | RawStringLiteral | DateLiteral | TodLiteral | DtLiteral
    | InterpolatedString | InterpolatedRawString
    | {CurrentToken.Text is "compact" or "json"}? Identifier (RawStringLiteral | InterpolatedRawString)
    | {AdjacentStringPrefix()}? Identifier (StringLiteral | RawStringLiteral | InterpolatedString | InterpolatedRawString)
    ;

builtinType
    : BOOL | BYTE | SBYTE | SHORT | USHORT | INT | UINT | FLOAT | DOUBLE
    | TIME | STRING | DATE | TOD | DT | WORD | DWORD
    ;

// Lexer: keywords must precede Identifier.
USING: 'using';
NAMESPACE: 'namespace';
TYPE: 'type';
INTERFACE: 'interface';
PROGRAM: 'program';
ENUM: 'enum';
STRUCT: 'struct';
GLOBAL: 'global';
EXTERN: 'extern';
RETAIN: 'retain';
IN: 'in';
OUT: 'out';
REF: 'ref';
VOID: 'void';
BOOL: 'bool';
BYTE: 'byte';
SBYTE: 'sbyte';
SHORT: 'short';
USHORT: 'ushort';
INT: 'int';
UINT: 'uint';
FLOAT: 'float';
DOUBLE: 'double';
TIME: 'time';
STRING: 'string';
DATE: 'date';
TOD: 'tod';
DT: 'dt';
WORD: 'word';
DWORD: 'dword';
IF: 'if';
ELSE: 'else';
DO: 'do';
WHILE: 'while';
FOR: 'for';
FOREACH: 'foreach';
BREAK: 'break';
CONTINUE: 'continue';
RETURN: 'return';
TRUE: 'true';
FALSE: 'false';
OR_OR: '||';
AND_AND: '&&';
EQ: '==';
NE: '!=';
LE: '<=';
GE: '>=';
SHL: '<<';
SHR: '>>';
ASSIGN: '=';
FATARROW: '=>';
PLUS_ASSIGN: '+=';
MINUS_ASSIGN: '-=';
STAR_ASSIGN: '*=';
SLASH_ASSIGN: '/=';
PERCENT_ASSIGN: '%=';
SHL_ASSIGN: '<<=';
SHR_ASSIGN: '>>=';
INCREMENT: '++';
DECREMENT: '--';
PIPE_ASSIGN: '|=';
AMP_ASSIGN: '&=';
CARET_ASSIGN: '^=';
LT: '<';
GT: '>';
PLUS: '+';
MINUS: '-';
STAR: '*';
SLASH: '/';
PERCENT: '%';
NOT: '!';
AMP: '&';
PIPE: '|';
CARET: '^';
TILDE: '~';
COLON: ':';
QUESTION: '?';
SEMI: ';';
COMMA: ',';
DOTDOT: '..';
DOT: '.';
LPAREN: '(';
RPAREN: ')';
LBRACE: '{';
RBRACE: '}';
LBRACK: '[';
RBRACK: ']';
TimeLiteral: (DecimalDigits TimeUnit '_'?)* DecimalDigits ('.' DecimalDigits)? TimeUnit;
fragment TimeUnit: 'ms' | 'min' | 'm' | 's' | 'h' | 'd';
// D-047 and T03: calendar literals @date, @time, @dateTtime.
// Calendar validity is checked by the AST builder (TK0010).
DateLiteral: '@' CalendarDate;
TodLiteral: '@' ClockTime;
DtLiteral: '@' CalendarDate 'T' ClockTime;
fragment CalendarDate: Digit+ '-' Digit+ '-' Digit+;
fragment ClockTime: Digit+ ':' Digit+ (':' Digit+ ('.' Digit+)?)?;
// Base-prefixed integer literals must precede MalformedNumber (equal length: the first rule wins).
HexLiteral: '0' [xX] HexDigit ('_'? HexDigit)*;
BinaryLiteral: '0' [bB] BinaryDigit ('_'? BinaryDigit)*;
OctalLiteral: '0' [oO] OctalDigit ('_'? OctalDigit)*;
fragment HexDigit: [0-9a-fA-F];
fragment BinaryDigit: [01];
fragment OctalDigit: [0-7];
fragment DecimalDigits: Digit ('_'? Digit)*;
// D-053: optional exponent for double values (1.5e300, 2.5E-3); without '.' only with an exponent (1e6)
RealLiteral: DecimalDigits '.' DecimalDigits Exponent? | DecimalDigits Exponent;
fragment Exponent: [eE] [+-]? DecimalDigits;
IntegerLiteral: DecimalDigits;
// r1: a number immediately followed by letters that do not form a time unit
// (e.g. `500msx`, `5sec`, `12abc`) is one malformed token instead of silently
// splitting into a literal and an identifier. Must follow TimeLiteral: for equal
// length matches (`500ms`) ANTLR picks the first rule.
MalformedNumber: DecimalDigits ('.' DecimalDigits)? [eE] [+-] [a-zA-Z_0-9]*
               | DecimalDigits ('.' DecimalDigits)? [a-zA-Z_] [a-zA-Z_0-9]*;
RawStringLiteral: '"""' RawStringCharacter* '"""';
StringLiteral: '"' (EscapeSequence | ~["\\\r\n])* '"';
// X04/X05: the AST builder splits a template into text and holes. A hole of $"..." may contain strings and one level
// of nested braces (a switch expression).
InterpolatedRawString: '$$"""' RawStringCharacter* '"""';
InterpolatedString: '$"' (EscapeSequence | '{{' | '}}' | InterpolationHole | ~["\\\r\n{])* '"';
fragment InterpolationHole: '{' (HoleString | '{' (HoleString | ~["{}\r\n])* '}' | ~["{}\r\n])* '}';
fragment HoleString: '"' (EscapeSequence | ~["\\\r\n])* '"';
Identifier: [a-zA-Z_] [a-zA-Z_0-9]*;
fragment Digit: [0-9];
fragment EscapeSequence: '\\' ["\\nrt];
fragment RawStringCharacter: ~["] | '"' ~["] | '""' ~["];
LineComment: '//' ~[\r\n]* -> skip;
BlockComment: '/*' .*? '*/' -> skip;
// r1: error tokens. They are never used by parser rules, so any occurrence is a
// syntax error; the compiler maps them to dedicated diagnostics (TK0004/TK0005).
// A properly terminated string/comment always produces a longer match than these.
UnterminatedString: '$'? '"' (EscapeSequence | ~["\\\r\n])*;
UnterminatedRawString: ('$$')? '"""' RawStringCharacter* ('"' | '""')? EOF;
UnterminatedBlockComment: '/*' (~'*' | '*'+ ~[*/])* '*'*;
Whitespace: [ \t\r\n]+ -> skip;
