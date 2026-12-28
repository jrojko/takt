(* The ST counterpart. Import the individual POUs into Mosaic as needed. *)
(* #region gesture *)
FUNCTION_BLOCK fbGesture
VAR_INPUT
    Button : BOOL;
    LongPressTime : TIME;
END_VAR
VAR_OUTPUT
    Pressed, Released, HeldLong : BOOL;
END_VAR
VAR
    Seen, Previous : BOOL;
    Timer : TON;
END_VAR
Pressed := Seen AND Button AND NOT Previous;
Released := Seen AND NOT Button AND Previous;
Seen := TRUE;
Previous := Button;
Timer(IN := Button, PT := LongPressTime);
HeldLong := Timer.Q;
END_FUNCTION_BLOCK
(* #endregion gesture *)

(* #region light *)
FUNCTION_BLOCK fbLight
VAR_INPUT
    Button, Inhibit : BOOL;
END_VAR
VAR_IN_OUT
    Light : BOOL;
END_VAR
VAR
    Seen, Previous, Pressed : BOOL;
END_VAR
Pressed := Seen AND Button AND NOT Previous;
Seen := TRUE;
Previous := Button;
IF Inhibit THEN
    Light := FALSE;
ELSIF Pressed THEN
    Light := NOT Light;
END_IF;
END_FUNCTION_BLOCK
(* #endregion light *)

(* #region room *)
FUNCTION_BLOCK fbGroupLight
VAR_INPUT
    Button, OtherOn, Inhibit : BOOL;
    LongPressTime : TIME := T#1s;
END_VAR
VAR_IN_OUT
    Light : BOOL;
END_VAR
VAR_OUTPUT
    GroupOff : BOOL;
END_VAR
VAR
    Gesture : fbGesture;
    Armed, Pending : BOOL;
END_VAR
Gesture(Button := Button, LongPressTime := LongPressTime);
GroupOff := FALSE;
IF Inhibit THEN
    Light := FALSE;
    Armed := FALSE;
    Pending := FALSE;
ELSE
    IF Gesture.Pressed THEN
        Armed := TRUE;
        Pending := NOT Light AND OtherOn;
        IF NOT Pending THEN Light := NOT Light; END_IF;
    END_IF;
    IF Armed AND Button AND Gesture.HeldLong THEN
        Light := FALSE;
        GroupOff := TRUE;
        Armed := FALSE;
        Pending := FALSE;
    END_IF;
    IF Gesture.Released THEN
        IF Pending THEN Light := TRUE; END_IF;
        Pending := FALSE;
        Armed := FALSE;
    END_IF;
END_IF;
END_FUNCTION_BLOCK
(* #endregion room *)

(* #region timed *)
FUNCTION_BLOCK fbTimedLight
VAR_INPUT
    Button, Inhibit : BOOL;
    Timeout : TIME := T#60s;
    GracePeriod : TIME := T#30s;
    LongPressTime : TIME := T#1s;
    WarningEnabled : BOOL := TRUE;
    PermanentOnLongPress : BOOL := TRUE;
END_VAR
VAR_OUTPUT
    Light, Active : BOOL;
END_VAR
VAR
    Gesture : fbGesture;
    (* 0=off, 1=timing, 2=warning, 3=off-delay, 4=permanently on *)
    Mode : USINT;
    Armed : BOOL;
    NormalTimer, WarningTimer, GraceTimer : TON;
    T : TIME;
END_VAR
Gesture(Button := Button, LongPressTime := LongPressTime);
IF Inhibit THEN
    Mode := 0;
    Armed := FALSE;
ELSIF Gesture.Pressed THEN
    CASE Mode OF
        0: Mode := 1; Armed := TRUE;
        2, 3: Mode := 4;
        ELSE Mode := 0; Armed := FALSE;
    END_CASE;
END_IF;
IF NOT Button THEN Armed := FALSE; END_IF;
IF Armed AND PermanentOnLongPress AND Gesture.HeldLong THEN
    Mode := 4;
    Armed := FALSE;
END_IF;

NormalTimer(IN := Mode = 1, PT := Timeout);
IF Mode = 1 AND NormalTimer.Q THEN
    IF WarningEnabled THEN Mode := 2;
    ELSE Mode := 0; Armed := FALSE;
    END_IF;
END_IF;

(* For a fixed blinking pattern, one timer and windows of its ET are enough. *)
WarningTimer(IN := Mode = 2, PT := T#9s);
T := WarningTimer.ET;
IF Mode = 2 AND WarningTimer.Q THEN Mode := 3; END_IF;
GraceTimer(IN := Mode = 3, PT := GracePeriod);
IF Mode = 3 AND GraceTimer.Q THEN Mode := 0; Armed := FALSE; END_IF;

Active := Mode <> 0;
Light := (Mode = 1) OR (Mode = 3) OR (Mode = 4) OR
    ((Mode = 2) AND
     (((T >= T#1s) AND (T < T#3s)) OR
      ((T >= T#4s) AND (T < T#6s)) OR (T >= T#7s)));
END_FUNCTION_BLOCK
(* #endregion timed *)

(* #region house *)
(* Connect global BOOL symbols or map them in the project. *)
PROGRAM House
VAR_EXTERNAL
    LivingMainButton, LivingLampButton, LivingLedButton : BOOL;
    KitchenMainButton, KitchenWorktopButton : BOOL;
    HallButton, StairsLowerButton, StairsUpperButton, AllOff : BOOL;
    LivingMainLight, LivingLampLight, LivingLedLight : BOOL;
    KitchenMainLight, KitchenWorktopLight, HallLight, StairsLight : BOOL;
    ExitIndicator : BOOL;
END_VAR
VAR
    LivingLamp, LivingLed, KitchenWorktop : fbLight;
    LivingMain, KitchenMain : fbGroupLight;
    Hall, Stairs : fbTimedLight;
END_VAR

LivingLamp(Button := LivingLampButton, Inhibit := AllOff, Light := LivingLampLight);
LivingLed(Button := LivingLedButton, Inhibit := AllOff, Light := LivingLedLight);
LivingMain(Button := LivingMainButton,
    OtherOn := LivingLampLight OR LivingLedLight,
    Inhibit := AllOff, Light := LivingMainLight);
(* Turning off the group takes precedence over a secondary edge in the same cycle. *)
IF LivingMain.GroupOff THEN
    LivingLampLight := FALSE;
    LivingLedLight := FALSE;
END_IF;

KitchenWorktop(Button := KitchenWorktopButton, Inhibit := AllOff, Light := KitchenWorktopLight);
KitchenMain(Button := KitchenMainButton,
    OtherOn := KitchenWorktopLight, Inhibit := AllOff, Light := KitchenMainLight);
IF KitchenMain.GroupOff THEN KitchenWorktopLight := FALSE; END_IF;

Hall(Button := HallButton, Inhibit := AllOff,
    Timeout := T#60s, GracePeriod := T#30s);
Stairs(Button := StairsLowerButton OR StairsUpperButton,
    Inhibit := AllOff, Timeout := T#45s, GracePeriod := T#30s);

HallLight := Hall.Light;
StairsLight := Stairs.Light;
ExitIndicator := LivingMainLight OR LivingLampLight OR LivingLedLight
    OR KitchenMainLight OR KitchenWorktopLight OR Hall.Active OR Stairs.Active;
END_PROGRAM
(* #endregion house *)
