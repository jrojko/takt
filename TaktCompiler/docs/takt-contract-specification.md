# Entity contracts in Takt

Draft specification 1.5

The examples in Takt describe the proposed syntax. The blind and tank samples shorten the control logic.

## 1. What a contract solves

A contract says what the values and commands of one entity mean. When a component uses the contract `Cover`, both a web widget and the Home Assistant integration can recognize the closed state, the current position and the available commands. From the contract they learn, for example, that the position grows toward open and its unit is percent. The programmer writes these data once, in a library of contracts.

**Every published entity has a contract.** A contract attribute on a type can declare a composite entity, for example a light with brightness and color temperature. A contract attribute on a value or a method declares an entity made of a single value or command. A nested component can provide an already declared entity through an attribute on its member.

**`[Device]` on a type groups the entities of a published instance under one device.** The type can at the same time declare its own main entity, for example with `[Cover]`. For a type without `[Device]` the entities are published separately.

**Only `[Expose]` selects the instances to publish.** The entities declared for the given instance are written to the common catalog. From it the web and Home Assistant get the bindings for reading values and calling commands through the PLC interface.

The term **contract** means an external definition. An **entity** is its concrete use, for example a blind in the kitchen. An **HA domain** means the type of an entity in HA, for example `cover`. One contract has a stable identifier of its own and can have a corresponding HA domain.

## 2. Basic notation in Takt

```takt
[Device, Cover(DeviceClass = "blind")]
type Blind
{
    bool IsClosed => position == 0;
    byte Position => position;

    void Open()  { GoTo(100); }
    void Close() { GoTo(0); }
    void Stop()  { StopMotor(); }

    [Bind("SetPosition")]
    void GoTo(byte target) { /* passes the target to the control logic */ }

    // Internal variables and drive control.
}

[Expose(Id = "kitchenBlind", Name = "Blind", Area = "Kitchen"), Split]
Blind kitchenBlind;
```

`IsClosed`, `Position`, `Open`, `Close` and `Stop` are matched by name. `GoTo` has another name, so it needs `[Bind]`. `Position` is feedback from the drive. Sending `SetPosition` does not change it by itself.

`Id`, `Name` and `Area` are optional. An ordinary declaration can be just `[Expose, Split] Blind kitchenBlind;`. `Full` and `Split` determine the layout of the data for reading. `Fast` and `Slow` choose the period on an instance or on a single published member.

## 3. External contract file

One contract corresponds to one file `*.contract.json` in UTF‑8. Before type analysis the compiler loads the contracts from the standard library and from the libraries included in the project. `id` identifies the contract and `attribute` gives its name in Takt. A library can choose any file name. The order of files does not affect the result. The compiler selects a contract by the name of the attribute and the place where it is written. For single-item contracts that share the same attribute the type of the value also decides.

An example of a complete definition of the basic contract of a blind.

```json
{
  "schemaVersion": 1,
  "id": "takt.cover",
  "attribute": "Cover",
  "haDomain": "cover",
  "deviceClass": "blind",
  "name": "Blinds and shutters",
  "properties": {
    "IsClosed": { "type": "bool" },
    "Position": {
      "type": "integer", "required": false,
      "unit": "%", "min": 0, "max": 100,
      "name": "Position", "description": "0 = closed, 100 = open"
    },
    "IsOpening": { "type": "bool", "required": false },
    "IsClosing": { "type": "bool", "required": false },
    "TiltPosition": {
      "type": "integer", "required": false,
      "unit": "%", "min": 0, "max": 100
    }
  },
  "commands": {
    "Open":  { "required": false },
    "Close": { "required": false },
    "Stop":  { "required": false },
    "SetPosition": {
      "required": false,
      "write": { "property": "Position", "parameter": "position" },
      "parameters": [
        { "name": "position", "type": "integer", "unit": "%", "min": 0, "max": 100 }
      ]
    },
    "SetTiltPosition": {
      "required": false,
      "write": { "property": "TiltPosition", "parameter": "position" },
      "parameters": [
        { "name": "position", "type": "integer", "unit": "%", "min": 0, "max": 100 }
      ]
    },
    "OpenTilt":  { "required": false },
    "CloseTilt": { "required": false },
    "StopTilt":  { "required": false }
  }
}
```

### Fields and default values

| Place | Field | Meaning |
|---|---|---|
| Contract | `schemaVersion`, `id`, `attribute` | Required. The number of the format is now 1. `id` is a stable string with at least two segments separated by a dot. A segment has the form `[a-z][a-z0-9_]*`. `attribute` is a valid Takt identifier. |
| Contract | `name`, `description`, `deviceClass` | Optional default data. `deviceClass` gives the default class of the entity, for example `blind` or `temperature`. The declaration of an entity can refine it with the argument `DeviceClass` within the corresponding domain. |
| Contract | `haDomain` | Optional HA domain. Standard and custom contracts use the same rule. A missing field means a generic contract. |
| Contract | `stateClass` | Optional default state class of a numeric sensor. It determines how statistics are processed, for example `measurement`, `total` or `total_increasing`. |
| Contract | `properties`, `commands` | Dictionaries by the keys of the contract's properties and commands. A missing dictionary is empty. A contract must contain at least one member, and the names of properties and commands must not overlap. |
| Property | `type`, `access`, `required` | The type is required. `access` is `read` or `readWrite`, the default is `read`. `required` is `true` by default. |
| Command | `parameters`, `required`, `write` | An array of input parameters in the order of the call. A missing array means a command without parameters. `required` has the default value `true`. `write` describes a substitute binding to a write to a member. |
| Parameter | `name`, `type` | Required. Names of parameters are unique within a command. The client supplies all parameters. |
| Member or parameter | `name`, `description` | Optional descriptions. For a parameter `name` serves as its key. For a property and a command `name` is the displayed name and the dictionary gives the key. |
| Numeric property, interval or parameter | `unit`, `min`, `max`, `step` | Optional. The unit applies to the value transferred between the PLC and the client. The limits include the end values. The step describes the change offered by a control and must be positive. |
| Writable numeric property | `defaultMin`, `defaultMax` | Optional limits for cases when neither the contract nor the declaration in Takt gives a hard limit. |
| Enumeration property or parameter | `options` | Optional dictionary `Takt symbol → string for the client`. The codes must be nonempty and unique. |
| Contract | `features` | Optional dictionary of named features composed of several members. |

Names of attributes, members, parameters and keys for bindings are compared with letter case. Unknown fields, repeated JSON keys, a repeated `id` and a collision with a built-in attribute are errors. The prefix `takt.` belongs to the standard library. The key of a contract in the catalog is `id`. A change of the attribute name requires a change of the source code, and a change of `id` means another contract.

The same attribute name can be shared by contracts for different places, for example a composite contract on a type and a single-item contract on a value. On a value, contracts with non-overlapping sets of allowed Takt types can share a name. If two variants accepted `int`, for example, it is a collision already when the libraries are loaded. A contract with a single command must have an attribute name of its own among the contracts for methods. When an attribute is used, exactly one variant matching the declaration must exist.

### Types and compatibility

| Type in the contract | Corresponding declaration in Takt |
|---|---|
| `bool` | `bool` |
| `integer` | `byte`, `sbyte`, `short`, `ushort`, `int`, `uint` |
| `number` | The same integer types, `float` and `double` |
| `string` | A string supported by the common catalog and transfer |
| `enum` | A Takt enumeration type with unambiguous values |
| `duration` | `time`, a signed interval in milliseconds |
| `time` | `tod`, time of day without a date and a time zone |
| `date` | `date`, a calendar date |
| `datetime` | `dt`, a calendar date with time without a time zone |

The catalog keeps the logical type of the value and the concrete Takt type for access to the PLC. In the exchange with a client an interval is expressed in whole milliseconds, time of day as `HH:mm:ss[.fff]`, a date as `YYYY-MM-DD` and a date with time as local ISO 8601 without an offset. Inputs are checked against the valid values and the range of the concrete Takt type.

For reading, the catalog uses the concrete Takt type to decode the value from the PLC. Before a write or a call the declared type, the range and the representability of the value in the target type are verified. The range of numbers is finite, the values `min`, `max`, `defaultMin`, `defaultMax` and `step` are JSON numbers and must be whole for `integer`. If both limits are given, the lower may equal the upper. A fraction for an integer target and an invalid enumeration code are rejected. There is no narrowing by overflow, no clamping to the limits and no rounding of a fraction to an integer. For `float` and `double` the ordinary conversion to their finite representation is used. A client marks an undefined state or an invalid transferred value as unknown.

For an enumeration without `options` the names of the Takt items are used for clients. With `options` every item of the used enumeration must have a corresponding key in the dictionary. An enumeration can support a subset of the dictionary, which is common for thermostat modes. The catalog contains only the codes that are really supported. The symbol, the name in the UI and the numeric representation in the PLC are separate data.

A `read` property requires a readable value. `readWrite` requires reading and writing. A command can be bound to an instance method `void` with the same number of inputs and compatible types, or to a write to a member by the following rule. Parameters are matched by order and the catalog uses the names from the contract. Parameters passed by reference and output parameters are not valid inputs of a command. If a method has default values of parameters, the client still sends all inputs written in the contract.

### A command performed by a write to a member

For a command a contract can say which value to write to a property of the same entity. The same mechanism can be used in any contract. In the definition of a light the `commands` items for turning on and off look like this.

```json
{
  "TurnOn":  { "write": { "property": "IsOn", "value": true } },
  "TurnOff": { "write": { "property": "IsOn", "value": false } }
}
```

`write.property` refers to a property of the contract. `write.value` gives a constant for a command without parameters. `write.parameter` for a command with one parameter names its parameter, for example `"write": { "property": "Brightness", "parameter": "level" }` for `SetBrightness(level)`. The type of the source must match the type of the property. A command with several parameters, for example `SetRgb(red, green, blue)`, cannot be expressed by this shortcut.

The compiler gives priority to a valid method found explicitly or by name. If the method is missing, it uses `write` for an instance property with a getter and a setter or for a writable instance variable assigned explicitly with `[Bind]`. In the first case it calls the setter, in the second it writes to the original variable. An incompatible method that was found is an error even if a valid binding for a write exists.

```takt
[Light]
type RelayLight
{
    [Bind("IsOn")]
    bool relay;
}
```

Clients still work with the same command by the contract. The catalog gives its executable binding. A client uses the same command channel for a method, a setter and a direct write. The PLC handles the kind of binding. A write applies the limits of both the command parameter and the target property. The command can be used even if the contract provides the property itself to clients as read-only. Required items and `features` are evaluated only after these bindings are resolved.

### A composite feature

A single optional member can exist on its own. The position of a blind and the command to change the position are such a case. A feature that makes sense only with several members has the array `members` in `features`. When all are found, the compiler writes the feature to the catalog. When only some are found, it prints an error diagnostic. When all are missing, the feature is left out.

For example one of the `features` items of a light.

```json
{
  "rgb": {
    "members": ["Red", "Green", "Blue", "SetRgb"],
    "requires": ["Brightness", "SetBrightness"]
  }
}
```

`requires` adds members that must be available once the feature is active. They do not activate it by themselves. The keys of `features` are stable identifiers of features. Members in `members` must be optional, may belong to only one such group and must not repeat within a group. `requires` refers to existing members of the contract. A group must have at least one member in `members`.

## 4. Rules of the notation in Takt

| Target | Notation and effect |
|---|---|
| A device | `[Device]` on a type groups the entities of a concrete published instance. It can be combined with a contract on the same type. |
| An entity composed of several members of a type | `[Cover]` on a type declares the main entity with the key `main`. A type can have one main entity. Another composite entity has an explicit local key as a positional argument of the attribute. |
| An entity made of one member | `[Sensor]` on a value or `[Button]` on a method creates a separate entity. The marked member is matched automatically to the only item of the contract. |
| Taking over the entity of a nested component | `[Entity]` takes over the main entity of its type. A contract attribute, for example `[Light]`, selects an already declared entity with this contract. |
| Explicit matching of a member of a composite entity | `[Bind("Position")]` targets a member of the main entity. `[Bind("vent.Percentage")]` targets a member of the named entity `vent`. Several `Bind` attributes on one member allow intentional sharing. |
| Making a concrete instance available | `[Expose("south", Name = "South window", Area = "Living room")]` at a component instance makes its declared entities available. At a separate global value `[Expose]` makes available the entity described by the contract on the same declaration. |

**A single-item contract contains exactly one item, which is a required property or a required command.** All items in `properties` and `commands` count, including the optional ones. A single-item contract can be used directly on a value or a method. A composite contract, for example `Cover`, is declared on a type. On a member of a component type a contract attribute can select an entity that already exists.

The default local key of an entity declared or taken over on a member is the name of the member. The argument `Id` can change it. Local keys are valid Takt identifiers, the key `main` is reserved for the main entity, and a collision of keys within a published instance is an error.

`[Expose]` is written on the declaration of a concrete instance, including a separate global variable. A positional string is a shortcut for `Id = "…"`. `Name` and `Area` describe the instance. `[Expose]` is not written on the definition of a type or on its members. The contract determines the access to a value. The following part describes the layout and the periods.

### Taking over the entity of a nested component

`[Entity]` is written on a member of a component type whose type declares a main entity. It accepts the named arguments `Name` and `Id`. An explicit contract attribute can also select another declared entity of the same type. The selection is valid if exactly one entity uses the given contract. The compiler reports an error if the main entity for `[Entity]` is missing, the given contract is not used on the type or several entities match the selection.

The taken-over entity uses the contract, features and bindings of the nested component. Both reading and commands go to the same nested instance. The attribute on the member determines its local key in the parent instance and can refine the name.

```takt
[Light]
type TunableLight
{
    bool IsOn { get; set; }
    byte Brightness { get; set; }
    int ColorTempKelvin { get; set; }
}

[Device]
type RoomUnit
{
    [Entity(Name = "Ceiling light")]
    TunableLight ceiling;

    [Light(Name = "Reading light")]
    TunableLight reading;

    [Temperature(Name = "Temperature")]
    float temperature;
}

[Expose("livingRoom", Name = "Room unit", Area = "Living room"), Split]
RoomUnit livingRoom;
```

Both lights take over the main entity of the type `TunableLight`. In HA a device with the entities `ceiling`, `reading` and `temperature` is created. Brightness and color temperature are items of each light entity. The attribute `[Temperature]` on the value declares the temperature entity directly.

### Read period and layout

`[Fast]` and `[Slow]` can be given on a single published member, including a member bound to a composite entity. The period of a member has priority over the period of the instance. If the instance does not give one either, the default setting of the project is used. `Fast` and `Slow` together on one declaration are an error. The attribute selects a read group whose concrete interval is set by the project or the client. Access to commands is governed by the command channel.

```takt
type Davis
{
    [Temperature, Slow]
    float OutsideTemperature;

    [Humidity, Slow]
    float OutsideHumidity;

    [WindSpeed, Fast]
    float WindSpeed;
}

[Expose, Split]
Davis weather;
```

`Full` and `Split` determine the extent of the transferred data. With `Split` the fast and slow values get separate read ranges, so each group can be transferred in its own period. In the example above a fast read transfers the wind speed. The same notation allows `[Fast]` on the property `Position` of a blind and `[Slow]` on its diagnostic member. If the same member is used in several entities, it has a common read binding and period.

With `Full` the block of the instance's own stored data is transferred as a whole in the fastest period of its published values. A client can refresh the slow items from this block in their own period. `Split` serves for separate transfer by period. Computed values are made available through read storage by their period. In both modes the catalog describes only the values and commands defined by contracts.

### How the compiler creates entities

1. For a contract attribute on a value or a method it verifies the declared type and the access to the value or the signature of the method. It binds the marked member to the only property or command of the contract. `[Sensor]` on a `bool` selects a binary sensor. A number, `string` and `enum` select a numeric, text or enumeration sensor. `DeviceClass` is verified only for the selected variant.
2. For composite entities it resolves the explicit bindings `[Bind]`. A property of the contract can be bound to an instance property or a member variable. A command accepts an instance method. Two explicit bindings to the same item are an error.
3. For the items of the main entity not yet bound it compares names. It considers properties and methods declared in the type. An internal variable with a corresponding name needs an explicit `[Bind]`. It leaves out of the automatic matching members with a contract attribute of their own or an explicit binding. Of several overloads it selects the only compatible method. It reports an ambiguity or an incompatible signature as an error.
4. Items of other composite entities are bound explicitly. For commands without a method the compiler tries the substitute binding from `write`. All declared entities are checked for required members, access and composite features, even for a type that has no published instance yet.
5. For `[Entity]` or an explicit contract attribute on a member of a component type the compiler takes over the selected entity including the resolved bindings. It verifies the local keys of all declared and taken-over entities.
6. It writes the entities for the instances selected by the attribute `[Expose]` to the catalog. If the type of a published instance has `[Device]`, it assigns the identifier of the common device to its entities. A taken-over entity is placed by the parent published instance.

An example of a blind with separate information about wind protection and a command to resume the automatic mode.

```takt
[Device, Cover(DeviceClass = "blind")]
type Blind
{
    bool IsClosed => position == 0;
    byte Position => position;

    [Sensor(Name = "Wind protection", DeviceClass = "safety")]
    bool WindLock => windLock;

    [Button(Name = "Resume automatic mode")]
    void ResumeAutomatic() { /* resumes the automatic mode */ }
}

[Expose("kitchenBlind", Name = "Blind", Area = "Kitchen"), Split]
Blind kitchenBlind;
```

The instance `kitchenBlind` provides the entities `main`, `WindLock` and `ResumeAutomatic`. `WindLock` is bound to `IsOn` of a binary sensor and `ResumeAutomatic` to `Press` of a button. Both entities belong to the same device as the blind.

### Metadata and identity

A contract can supply the unit, limits and default `deviceClass` and `stateClass`. For a numeric sensor the declaration of an entity can refine the default state class with the argument `StateClass`. A contract attribute can refine `Name`, `Description` and `DeviceClass`. The compiler verifies the declared and the default `DeviceClass` by the domain of the selected contract if there are rules for it. For a single-item contract on a value it also accepts `Unit`, `Min`, `Max` and `Step` by the type of the value. For an item of a composite entity these metadata of the value can be given in its explicit binding `[Bind]`, for example `[Bind("Position", Step = 5)]`. If a member provides a simple entity of its own and is also explicitly bound to a composite entity, the data of each binding are evaluated by its contract and attribute.

```takt
[Expose]
[Number(Unit = "%", Min = 0, Max = 100, Step = 5)]
global byte fanLimit;
```

`Number` requires reading and writing. If the contract gives a unit, the unit given in Takt must be the same. Limits from Takt can narrow the range of the contract. For each limit the value from the declaration is used first, then the hard limit of the contract and finally `defaultMin` or `defaultMax`, if they exist. For a writable value the resulting interval is intersected with the range of its concrete type in Takt. The resulting interval must contain at least one value representable in Takt and is written to the catalog. The step is a recommendation for a control. The hard range of values accepted by a command comes from its contract and target type.

`Expose.Id` is a stable identifier of the instance within the project. The default value is the full path to the declared instance. The key of a catalog entity of a component is the pair of the identifier of the published instance and the local key of the entity. For a taken-over entity this local key is the name of the member or its explicit `Id`. For a separate global value its instance identifier is enough. The HA integration adds the identity of the source to this key to distinguish different PLCs. A change of `Name`, `Area` or adding or removing `[Device]` does not change the key of an entity.

`Expose.Name` provides the default name of the main entity and for a type with `[Device]` also gives the name of the device. For a separate global value it can name its entity directly and has priority over the default name from the contract and over `Name` at the contract attribute. For an accompanying entity the explicit name in the contract attribute, the name of the contract or the local key is used, in this order. For a taken-over entity the `Name` given on the member has priority. `Area` is taken from the nearest parent published component with an explicit value. If an array is published, indexes are used in the identity of its elements. An explicit `Expose.Id` on a multiple declaration of single variables is an error, because it would assign the same identifier to all of them. The other common attributes apply to every declared name.

## 5. Basis of the standard library and mapping to HA

The column `haDomain` corresponds to the value given directly in the JSON of the contract. The integration creates an HA entity if the domain is given and an adapter can use the contract. An adapter can be common for compatible contracts of the same domain or specialized by `contractId`. For contracts without `haDomain` the web and the Designer work with the catalog in the usual way.

| Attribute | `haDomain` | Basis of the Takt contract | How HA uses it |
|---|---|---|---|
| `Light` | `light` | Required `IsOn: bool`, `TurnOn()`, `TurnOff()`. Optional features `brightness` = `Brightness: integer` + `SetBrightness(level)` (1–255), `colorTemperature` = `ColorTempKelvin: integer` + `SetColorTempKelvin(kelvin)`, `rgb` = `Red` + `Green` + `Blue` + `SetRgb(red, green, blue)` (0–255). Both color features require brightness. The optional `ColorMode: enum` is required when they are combined, see below. For color temperature optional readable `MinColorTempKelvin` and `MaxColorTempKelvin` can be given. | The adapter builds `supported_color_modes` and provides a valid `color_mode` when on. The command for setting brightness or color must match the request `light.turn_on` with the corresponding value. [Light](https://contributors.home-assistant.io/core/entities/light/) |
| `Cover` | `cover` | The complete example in § 3. The basis requires `IsClosed`. | `Position` belongs to `current_cover_position`. `SetPosition` turns on the feature of setting the position. `IsOpening` and `IsClosing` provide the state of movement. Separate commands for opening, closing, stopping and tilting activate the corresponding features. [Cover](https://contributors.home-assistant.io/core/entities/cover/) |
| `Fan` | `fan` | Required `IsOn: bool`, `TurnOn()`, `TurnOff()`. Optional pair `Percentage` + `SetPercentage(percentage)` in the range 0–100. For a fan with several speeds a component can give their number with the readable property `SpeedCount`. | `percentage` is the speed and 0 means off. From `SpeedCount` the adapter provides `speed_count`. [Fan](https://contributors.home-assistant.io/core/entities/fan/) |
| `Climate` | `climate` | Required `HvacMode: enum` and `SetHvacMode(mode)` with the same enumeration. Optional `CurrentTemperature: number` and the features `targetTemperature` (`TargetTemperature` + `SetTemperature(temperature)`) and `targetTemperatureRange` (`TargetTemperatureLow` + `TargetTemperatureHigh` + `SetTemperatureRange(low, high)`). For both features the targets and their parameters are of type `number`. The range requires `low ≤ high`. Temperatures in the first contract use °C. | The codes of the enumeration use `off`, `heat`, `cool`, `heat_cool`, `auto`, `dry`, `fan_only` by the features of the device. Measurements and targets go to the properties `native_*_temperature`. A single target and a pair of limits correspond to two feature flags of the same HA API. [Climate](https://contributors.home-assistant.io/core/entities/climate/) |
| `Sensor` on a number, `string` or `enum` | `sensor` | Readable `Value` of type `number`, `string` or `enum` in three contracts with a common attribute. | A number passes the value, the unit if any and `state_class`. Text is passed directly. An enumeration uses `device_class: enum` and passes the code and the list of available codes in `options`. [Sensor](https://contributors.home-assistant.io/core/entities/sensor/) |
| `Sensor` on `bool` | `binary_sensor` | Readable `IsOn: bool`. | `is_on` and `device_class` if any. [Binary sensor](https://contributors.home-assistant.io/core/entities/binary-sensor/) |
| `Switch` | `switch` | `IsOn: bool`, `TurnOn()`, `TurnOff()`. | The state and two standard switch commands. The variant of the attribute `[Switch]` directly on a value uses a single-item contract with the writable property `Value: bool`. The adapter reads the state from the value and writes to it when turning on and off. [Switch](https://contributors.home-assistant.io/core/entities/switch/) |
| `Number` | `number` | `Value: number` with the access `readWrite`. The definition gives `defaultMin: 0` and `defaultMax: 100`. Both limits can be changed at the declaration of the value within the range of the target type. The step is taken from the metadata, for an integer target the default step is 1. | `native_value`, `native_min_value`, `native_max_value`, `native_step` and `set_native_value`. [Number](https://contributors.home-assistant.io/core/entities/number/) |
| `Select` | `select` | `Option: enum` with the access `readWrite`. | `options` and `current_option` come from the codes of the enumeration, choosing an item writes the corresponding value. [Select](https://contributors.home-assistant.io/core/entities/select/) |
| `Button` | `button` | `Press()`. | A one-time command, without a state value in the PLC. [Button](https://contributors.home-assistant.io/core/entities/button/) |
| `Valve` | `valve` | The basis requires `IsClosed: bool`. Optional `Position: integer` and `SetPosition(position)` (0–100), `IsOpening`, `IsClosing`, `Open()`, `Close()`, `Stop()`. | The adapter sets `reports_position` by the readable position. HA then determines the open state from the position, for the two-state variant from `is_closed`. [Valve](https://contributors.home-assistant.io/core/entities/valve/) |
| `Time` | `time` | `Value: time` with the access `readWrite`. | A settable time of day. [Time](https://contributors.home-assistant.io/core/entities/time/) |
| `Date` | `date` | `Value: date` with the access `readWrite`. | A settable date. [Date](https://contributors.home-assistant.io/core/entities/date/) |
| `DateTime` | `datetime` | `Value: datetime` with the access `readWrite`. | The adapter converts between the local time of the PLC and time with a zone. [DateTime](https://contributors.home-assistant.io/core/entities/datetime/) |
| `Duration` | `number` | `Value: duration` with the access `readWrite`. | A settable interval. HA gets `device_class: duration`, the unit `s` and the default step `0.001 s`. [Number](https://contributors.home-assistant.io/core/entities/number/) |

For `DateTime` the integration must know the time zone of the PLC. A local value from the PLC that does not exist in this zone or is ambiguous is marked as unknown in HA. On a write the time with a zone is converted to the local time of the PLC and is used only when the conversion can be reversed unambiguously. Time of day and date are transferred directly.

`Duration` transfers signed whole milliseconds between catalog clients and the PLC. The HA adapter converts the value, limits and step to seconds. On a write it accepts only values that can be converted to whole milliseconds in the effective range. Limits `Min`, `Max` and `Step` at a `Duration` declaration are given in milliseconds. Without concrete limits the effective range comes from the type `time`.

An example of irrigation settings in a component type.

```takt
[Time(Name = "Irrigation start")]
tod start;

[Duration(Name = "Irrigation duration")]
time duration;
```

For a light without dimming `onoff` is used, with brightness control alone `brightness`, with a color feature its mode. For a combination of RGB and color temperature the component gives a readable enumeration property `ColorMode` whose codes are `rgb` and `color_temp`. The adapter checks the combination and completeness when the catalog is loaded and reports the concrete missing member or mode. The compiler performs the checks declared in the external contract. The single RGB components are read as part of the same light and set by the single command `SetRgb`. The explicit methods `SetBrightness`, `SetColorTempKelvin` and `SetRgb` make the setting and turn the light on. If all parameters are served by a write to a member, the adapter also calls `TurnOn` after the setting. A request without parameters calls `TurnOn` alone. For a request with both color and brightness the adapter passes the color first and then the brightness. The adapter takes the temperature limits of a concrete light from the readable properties, if the component provides them, and applies them before it sends a change. The web can use the same readable properties to limit a control.

A relay light can expose its state by a single property with a getter and a setter.

```takt
[Light]
type RelayLight
{
    bool IsOn
    {
        get => relay;
        set => relay = value;
    }

    bool relay;
}

[Expose, Split]
RelayLight kitchen, livingRoom, bedroom;
```

Instead of a setter, a relay light with the same contract can provide a readable `IsOn` and the methods `TurnOn()` and `TurnOff()`. A dimmer adds `Brightness`, and the command `SetBrightness` is made from the corresponding method or from a binding to a write to a member. The contract `Light` uses a similar notation for setting the color temperature, `Fan` for the speed, `Switch` for turning on and off and `Valve` for the position. In the contract `Cover` the complete example already gives the write for both the position and the tilt of the slats. For RGB there remain one method `SetRgb` and three readable components.

When it creates a native entity, the adapter verifies the required members, features, enumeration codes and the compatibility of the unit, `deviceClass` and `stateClass` with the domain. For modes it compares the set of codes of the readable property and of the command parameter. If a native entity cannot be built, the integration reports an error of this entity and builds the other ones. For a numeric input offered to clients the same effective range applies in the catalog too. The default limits of `Number` are therefore evaluated already when the catalog is built. Full support of all options of the HA domains can extend the contracts with new optional members.

HA creates entities by the catalog. For example `Position` inside the contract `Cover` remains an item of the blind. A separate entity for the same value can be declared with the attribute `[Sensor]` directly at the member. The integration provides the stable key to the HA registry as `unique_id`. The user can change the name or `entity_id`. [Entity registry](https://developers.home-assistant.io/docs/entity_registry_index/)

## 6. Contracts for concrete quantities and devices

### A temperature sensor from one value

A library can name a commonly used quantity with a separate contract. The standard `Temperature` gives the unit, the default class of the entity, the kind of measurement for statistics and the way of passing the value to HA.

```json
{
  "schemaVersion": 1,
  "id": "takt.temperature",
  "attribute": "Temperature",
  "name": "Temperature",
  "haDomain": "sensor",
  "deviceClass": "temperature",
  "stateClass": "measurement",
  "properties": {
    "Value": { "type": "number", "unit": "°C" }
  }
}
```

```takt
type RoomClimate
{
    [Temperature]
    float temperature;
}

[Expose, Split]
RoomClimate livingRoom;

[Expose("outdoorTemperature", Name = "Outdoor temperature"), Slow]
[Temperature]
global float outdoorTemperature = 0;
```

The member `temperature` and the global variable `outdoorTemperature` are bound to `Value` automatically. Both entities take the unit `°C`, the class `temperature` and the statistics mode `measurement` from the contract. The first is made available together with the instance `livingRoom`. The second gets its own identifier and name from `[Expose]`. In both cases the catalog keeps `contractId` with the value `takt.temperature`. By `haDomain` HA uses the standard sensor adapter.

In the same way projects and libraries can define their own contracts for concrete quantities. The examples of standard numeric sensors use `haDomain: "sensor"`.

| Contract | Unit | `deviceClass` | Default `stateClass` |
|---|---|---|---|
| `Temperature` | °C | `temperature` | `measurement` |
| `Humidity` | % | `humidity` | `measurement` |
| `Pressure` | hPa | `pressure` | `measurement` |
| `Power` | W | `power` | `measurement` |
| `Energy` | kWh | `energy` | The declaration chooses by the behaviour of the counter |
| `WindSpeed` | m/s | `wind_speed` | `measurement` |
| `Voltage` | V | `voltage` | `measurement` |
| `Current` | A | `current` | `measurement` |
| `Illuminance` | lx | `illuminance` | `measurement` |
| `BatteryLevel` | % | `battery` | `measurement` |

For `Energy` you can use `[Energy(StateClass = "total")]` for a running total or `[Energy(StateClass = "total_increasing")]` for a growing counter that is reset now and then. The behaviour of the concrete value determines the class. The adapter does not derive it from the unit. [HA state classes and statistics](https://contributors.home-assistant.io/core/entities/sensor/#state-classes)

### A tank with several members

A library can also add a contract for a specialized web widget, for example a level gauge. It is enough to add the file to the library of the project and use the attribute `[WaterTank]`. The same instance can offer a separate sensor when its member gets a single-item contract. For an entity of its own in HA the library can give `haDomain`, and the integration can register a specialized adapter by the `id` of the contract. The sample tank uses a generic contract for the web.

```json
{
  "schemaVersion": 1,
  "id": "house.water_tank",
  "attribute": "WaterTank",
  "name": "Tank",
  "properties": {
    "Level": { "type": "number", "unit": "%", "min": 0, "max": 100 },
    "Volume": { "type": "number", "unit": "l", "min": 0, "required": false }
  },
  "commands": {
    "StartFilling": { "required": false },
    "StopFilling": { "required": false }
  }
}
```

```takt
[WaterTank]
type Tank
{
    float Level => level;

    [Sensor(Unit = "l", DeviceClass = "volume")]
    float VolumeLitres => litres;

    // Internal measurement and control of filling.
}

[Expose, Split]
Tank rainwater;
```

The tank widget gets `Level`. The amount of water has a sensor entity of its own next to the tank entity. The web can use it in a separate binding. If the widget should also get the item `Volume` of the contract `WaterTank`, `[Bind("Volume")]` can be added to `VolumeLitres` next to `[Sensor]`.

## 7. Groups of references

`[Expose]` on a group of references puts a named list of instances and their common commands in the catalog. The following member of a program assumes that `kitchen`, `livingRoom` and `bedroom` implement `ILighting` and have an `[Expose]` of their own.

```takt
[Expose(Name = "All lights")]
ref ILighting[] allLights = [&kitchen, &livingRoom, &bedroom];
```

The compiler writes the identity and name of the group by the usual rules of `Expose`. The list of members keeps the order and repeated references. A reference to an instance without `[Expose]` is an error. The first version works with membership known at compile time. An empty group provides an empty list and no common commands.

### Common commands

The compiler takes the intersection of the commands from the published entities of the members. A command is identified by the triple of `contractId`, the local key of the entity and the key of the command. If all three instances provide `TurnOff` of the main entity `takt.light`, the Designer offers this command at the group too. A command available only to some members does not appear in the group. If the effective limits or enumeration codes of parameters differ, the catalog uses the values acceptable for all members. With an empty intersection it leaves the command out.

A client sends a single command to the group. The handler verifies the arguments for all targets before the first call, then uses the existing procedure of a group call in the order of references. For each member it performs its already resolved binding to a method, a setter or a direct write. It evaluates value arguments once. A repeated reference is served repeatedly, the same as in an ordinary Takt group call. If the interface declares the method `TurnOff()`, it can be called in Takt directly by writing `allLights.TurnOff()`.

The record of a group contains the members and commands for catalog clients. The common state is left to the program, because `any` and `all`, for example, answer different questions. If a group should appear in HA as a full light, an ordinary component with `[Light]`, an explicitly chosen aggregation of the state and group commands can be created. Its instance is published with `[Expose]`.

## 8. Compiler output and verification cases

The logical catalog contains the identifier of the published instance, the key of the entity, `contractId`, the identifier of the device if any, the domain of the standard HA adapter if any, the active features, the resulting metadata and the bindings from the contract keys to the published values and commands. For values and parameters it gives the concrete transferred type, access, unit, limits and enumeration codes if any. The catalog takes the results of compiling the contracts, and a client works directly with the catalog when it loads a project. Physical addresses and the division into data segments are filled in by the existing procedure after the compilation by Mosaic. The record of a group contains its own identifier, name, references to the published instances and common commands. The read bindings of values carry whether they belong to the fast or the slow group.

### Pilot set of contracts

The common mechanism can first be verified on the following contracts. The complete standard library can be made after these cases are verified.

| Contract | What it verifies |
|---|---|
| `Temperature` | One readable value with a predefined unit and classes. |
| `Sensor` | Selection of the contract by the type of the value. |
| `Number` | Reading, writing, effective limits, step and unit. |
| `Light` | Methods, setters, direct write, features and common commands of a group. |
| `Cover` | A composite entity, accompanying entities and different read periods of one instance. |
| `WaterTank` | A custom contract from a library without changes of the compiler. |
| `Climate` | Enumerations, commands with several parameters and composite features. |

### Verification cases

| Case | Expected result |
|---|---|
| A blind reports its position and knows only `Open` and `Close`. | The web shows the position. HA does not get the feature of setting the position. |
| `SetPosition` uses `byte` and the client sends 110. | The input is rejected by the range of the contract 0–100. |
| A relay light, a dimmer and a light with RGB use the same attribute. | The mode `onoff`, `brightness` or `rgb` is created, respectively. |
| An RGB light declares only two components. | The compiler reports the incomplete feature `rgb`. |
| `[Sensor]` on a member of type `bool` and `[Sensor]` on a member of type `float`. | A binary and a numeric sensor with separate keys are created in the catalog. |
| `[Sensor]` on a member of type `string` and on a readable enumeration of the operating mode. | The catalog keeps the text and the enumeration codes. In HA the enumeration sensor has the class `enum` and the corresponding list of options. |
| `[Time]` on `tod` and `[Duration]` on `time`. | The catalog distinguishes a time of day and a time interval. The HA adapter converts, for example, `1 500 ms` to `1.5 s` and back with the same value. |
| `[Light]` with the setter `IsOn`, with methods or with a member variable and `[Bind("IsOn")]`. | The client calls the same command. The PLC performs the corresponding binding. A valid method has priority. |
| `[Cover]` written directly on the readable `IsClosed`. | The compiler reports that the composite contract also contains other items, even if optional ones. |
| `Davis` with temperature and humidity marked `Slow` and wind marked `Fast`. | `Split` allows the wind to be read separately. `Full` transfers the whole block in the fast period and the catalog keeps the period of each value. |
| A published `[WaterTank]` without `haDomain`. | The catalog provides the contract to the web and the Designer. The integration does not create an HA entity from it. |
| The group `allLights` contains three published instances with different bindings of the command `TurnOff`. | The Designer gets the references in the order of declaration and one common command. The PLC uses the binding of each target. A command available only to some of the members is not published. |
| A group refers to an instance without `[Expose]`. | The compiler reports an error. |
| `[Sensor(DeviceClass = "temperature")]` on `bool`. | The compiler selects the binary contract by the type and reports an incompatible class. |
| `[Temperature]` on a member of a component and on a published global value. | Both entities take the unit `°C`, the class `temperature` and the statistics mode `measurement`. The catalog keeps the identifier of the contract and uses the standard domain `sensor`. |
| A component without a contract on the type has a member with `[Temperature]` and an internal value without a binding. Its instance has `[Expose]`. | One temperature entity is created in the catalog. The internal value is not written to the catalog. |
| `RoomUnit` with two lights and a thermometer. | `[Entity]` and the explicit `[Light]` take over the same bindings of the main entity of their lights. `[Temperature]` declares a third entity directly on the value. |
| The same `RoomUnit` with and without `[Device]`. | In both cases the same keys of three entities are created. `[Device]` groups them under one device. |
| The type of a blind has `[Device, Cover]` and a member with `[Sensor]`. | The device contains the main entity of the blind and an accompanying sensor. |
| `[Entity]` on a member without a main entity or `[Light]` on a member with two declared `Light` entities. | The compiler reports a missing or ambiguous selection. |
| Two instances of the same type, one of which has `[Expose]`. | Only the entities of the marked instance are written to the catalog. `[Expose]` on a type or its member is an error. |
| The user renames a blind and moves it to another room. | The catalog identity, web bindings and the unique identity in HA stay valid. |
| `house.water_tank` is added to a library. | The compiler accepts `[WaterTank]`. The Designer offers its actual members and a widget can be assigned by `contractId`. |
