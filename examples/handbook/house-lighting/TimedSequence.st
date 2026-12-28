FUNCTION_BLOCK fbTimedSequence
VAR_INPUT
    Button : BOOL;
    Stop : BOOL;
END_VAR
VAR_OUTPUT
    Light : BOOL;
END_VAR
VAR
    Seen, Previous, Pressed : BOOL;
    Phase : USINT; (* 0=off, 1=normal light, 2=warning and off-delay *)
    NormalTimer, WarningTimer : TON;
    T : TIME;
END_VAR

Pressed := Seen AND Button AND NOT Previous;
Seen := TRUE;
Previous := Button;

IF Stop THEN
    Phase := 0;
ELSIF Pressed THEN
    Phase := 1;
END_IF;

(* On a new press, reset the timer; the next cycle starts it. *)
NormalTimer(IN := Phase = 1 AND NOT Pressed, PT := T#60s);
IF Phase = 1 AND NormalTimer.Q THEN Phase := 2; END_IF;
WarningTimer(IN := Phase = 2, PT := T#39s);
IF Phase = 2 AND WarningTimer.Q THEN Phase := 0; END_IF;
T := WarningTimer.ET;

Light := (Phase = 1) OR
    ((Phase = 2) AND
     (((T >= T#1s) AND (T < T#3s)) OR
      ((T >= T#4s) AND (T < T#6s)) OR (T >= T#7s)));
END_FUNCTION_BLOCK
