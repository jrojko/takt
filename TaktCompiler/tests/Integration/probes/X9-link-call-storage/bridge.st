FUNCTION_BLOCK LinkBridge
VAR_INPUT
    power : BOOL;
END_VAR
VAR_OUTPUT
    found : UDINT;
END_VAR
VAR_TEMP
    saved : UDINT;
END_VAR
    {ASM}
    LEAX byte %X0
    WRY saved
    LDY saved
    WRX found
    {END_ASM}
END_FUNCTION_BLOCK
