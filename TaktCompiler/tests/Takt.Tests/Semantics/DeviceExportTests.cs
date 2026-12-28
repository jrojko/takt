using Takt.Compiler.Exports;

namespace Takt.Tests.Semantics;

/// <summary>D-088: declarative model of the shared web / Home Assistant export ([Device], properties, instance selection).</summary>
public class DeviceExportTests : SemanticTestBase
{
    [Theory]
    [InlineData("program P { [ACCESS,HaSwitch(Name=\"S\",Id=\"s\")] bool flag; void Takt(){} }")]
    [InlineData("[ACCESS,HaButton(Name=\"B\",Id=\"b\")] global bool flag; program P {void Takt(){}}")]
    [InlineData("type L {[ACCESS] bool state;} program P {[HaLight(Name=\"L\",Id=\"l\")] L lamp; void Takt(){}}")]
    [InlineData("[ACCESS] global bool flag; type L {out bool state;} program P {[HaLight(Name=\"L\",Id=\"l\")] L lamp={state=flag}; void Takt(){}}")]
    public void Direct_commands_require_writable_public_targets(string source)
    {
        Assert.Contains(Compile(source.Replace("ACCESS", "PublicOut")).Diagnostics, d => d.Code == "TK5011");
        Ok(source.Replace("ACCESS", "Public"));
        Ok(Prog("", "[PublicOut, HaBinarySensor(Name=\"S\",Id=\"s\")] bool flag;"));
    }

    private const string Dimmable = """
        [Device("light")]
        type DimmableLight
        {
            bool isOn;
            byte level = 100;

            [Control("on")]
            bool On { get => isOn; set => isOn = value; }

            [Control("brightness", Max = 100, Unit = "%")]
            byte Brightness
            {
                get => level;
                set { if (value <= 100) { level = value; } else { level = 100; } }
            }
        }
        """;

    private const string Blind = """
        [Device("cover", Strategy = "split", Segment = "slow")]
        type Blind
        {
            bool up;
            bool down;
            ushort pos;
            ushort angle;
            int mode;

            [Status("position", Min = 0, Max = 1000, Unit = "‰", Segment = "fast")]
            ushort Position => pos;

            [Status("tilt")]
            ushort Tilt { get => angle / 10; }

            [Command("open")] void Open() { mode = 1; }
            [Command("close")] void Close() { mode = 2; }
            [Command("stop")] void Stop() { mode = 0; }
            [Command("set_position")] void SetPosition(ushort position, ushort tilt) { pos = position; angle = tilt; }

            void Takt() { up = mode == 1; down = mode == 2; }
        }
        """;

    [Fact]
    public void Light_profile_properties_and_sources()
    {
        var c = Ok(Dimmable + """
            program House
            {
                [Web] DimmableLight chodba;
                [HaLight(Name = "Pracovna", Id = "pracovna")] DimmableLight pracovna;
                [Web(Name = "Obývák", Id = "obyvak", Segment = "slow"), HaLight(Name = "Obývák", Id = "obyvak")] DimmableLight obyvak;
                DimmableLight servis;
                void Takt() { }
            }
            """);

        var device = Assert.Single(c.DeviceExports.Types.Values);
        Assert.Equal("light", device.Profile.Name);
        Assert.Equal(HaPlatform.Light, device.Profile.HaPlatform);
        Assert.Equal(ExportStrategy.ProjectDefault, device.Strategy);
        Assert.Equal(["on", "brightness"], device.Members.Select(r => r.Name));

        var on = device.Member("on")!;
        Assert.Equal(DeviceExportMemberKind.Control, on.Kind);
        Assert.Equal(PropertySourceKind.Field, on.Source!.Kind);
        Assert.Equal("isOn", on.Source.Member!.Name);
        Assert.Equal("isOn", on.SetterField!.Name);
        Assert.True(on.CanRead && on.CanWrite);

        var brightness = device.Member("brightness")!;
        Assert.Equal(PropertySourceKind.Field, brightness.Source!.Kind);
        Assert.Null(brightness.SetterField);   // the setter limits the value
        Assert.NotNull(brightness.Setter);
        Assert.Null(brightness.Min);
        Assert.Equal(100, brightness.Max);
        Assert.Equal("%", brightness.Unit);

        Assert.Equal(["House.chodba", "House.pracovna", "House.obyvak"], c.DeviceExports.Instances.Select(i => i.Symbol));
        var chodba = c.DeviceExports.Instances[0];
        Assert.Equal(ExportTargets.Web, chodba.Targets);
        Assert.Equal("House.chodba", chodba.Web!.Id);
        Assert.False(chodba.Web.IsExplicitId);

        var pracovna = c.DeviceExports.Instances[1];
        Assert.Equal(ExportTargets.HomeAssistant, pracovna.Targets);
        Assert.Equal(new DeviceEntity("pracovna", "Pracovna", HaPlatform.Light, null), pracovna.Ha);

        var obyvak = c.DeviceExports.Instances[2];
        Assert.Equal(ExportTargets.Web | ExportTargets.HomeAssistant, obyvak.Targets);
        Assert.Equal("obyvak", obyvak.Web!.Id);
        Assert.Equal("Obývák", obyvak.Web.Name);
        Assert.Equal("slow", obyvak.SegmentOf(on));
    }

    [Fact]
    public void Profile_binding_does_not_use_the_legacy_light_state()
    {
        // A [Device] light with its own 'state' field: [HaLight] binds the profile, not the D-034 'state' cell.
        var c = Ok("""
            [Device("light")]
            type L
            {
                bool state;
                [Control("on")] bool On { get => state; set => state = value; }
            }
            program P { [HaLight(Name = "A", Id = "a")] L a; void Takt() { } }
            """);
        Assert.Empty(PublicExports.Compute(c).Entities);
        Assert.Empty(PublicExports.Compute(c).Cells);
        Assert.Equal("a", Assert.Single(c.DeviceExports.Instances).Ha!.Id);
    }

    [Fact]
    public void Legacy_HaLight_still_publishes_state()
    {
        var c = Ok("""
            type L { bool state; void Takt() { } }
            program P { [HaLight(Name = "A", Id = "a")] L a; void Takt() { a.Takt(); } }
            """);
        var entity = Assert.Single(PublicExports.Compute(c).Entities);
        Assert.Equal("P.a.state", entity.Symbol);
        Assert.True(c.DeviceExports.IsEmpty);
        Assert.Empty(c.DeviceExports.Types);
    }

    [Fact]
    public void Cover_profile_with_commands_and_segments()
    {
        var c = Ok(Blind + """
            type Room { [Web] Blind[2] blinds; }
            program House
            {
                [Web, HaCover(Name = "Hala", Id = "hala", DeviceClass = "blind")] Blind hall;
                Room room;
                void Takt() { }
            }
            """);

        var device = Assert.Single(c.DeviceExports.Types.Values);
        Assert.Equal(ExportStrategy.Split, device.Strategy);
        Assert.Equal("slow", device.Segment);

        var position = device.Member("position")!;
        Assert.Equal(DeviceExportMemberKind.Status, position.Kind);
        Assert.Equal(PropertySourceKind.Field, position.Source!.Kind);
        Assert.Null(position.Setter);
        Assert.Equal((0d, 1000d), (position.Min!.Value, position.Max!.Value));
        Assert.Equal(PropertySourceKind.Computed, device.Member("tilt")!.Source!.Kind);

        Assert.Equal(["open", "close", "stop", "set_position"], device.Commands.Select(r => r.Name));
        var set = device.Member("set_position")!;
        Assert.Equal(["position", "tilt"], set.Parameters.Select(p => p.Name));
        Assert.Equal("SetPosition", set.Member);
        Assert.False(set.CanRead);

        Assert.Equal(["House.hall", "House.room.blinds[0]", "House.room.blinds[1]"], c.DeviceExports.Instances.Select(i => i.Symbol));
        var hall = c.DeviceExports.Instances[0];
        Assert.Equal(new DeviceEntity("hala", "Hala", HaPlatform.Cover, "blind"), hall.Ha);
        Assert.Equal("fast", hall.SegmentOf(position));
        Assert.Equal("slow", hall.SegmentOf(device.Member("tilt")!));
        Assert.Equal("House.room.blinds[1]", c.DeviceExports.Instances[2].Web!.Id);
    }

    [Fact]
    public void Port_getter_and_nested_device()
    {
        var c = Ok("""
            [Device("light")]
            type Relay
            {
                out bool coil;
                [Control("on")] bool On { get => coil; set => coil = value; }
            }
            [Device("light")]
            type Lamp
            {
                out bool c;
                [Web] Relay inner = { coil = c };
                [Control("on")] bool On { get => inner.On; set => inner.On = value; }
            }
            program P
            {
                bool c1;
                [Web] Lamp lamp = { c = c1 };
                void Takt() { }
            }
            """);
        var relay = c.DeviceExports.Types.Values.Single(t => t.Type.Name == "Relay");
        Assert.Equal(PropertySourceKind.Port, relay.Member("on")!.Source!.Kind);
        Assert.Null(relay.Member("on")!.SetterField);   // a port, not a field
        var lamp = c.DeviceExports.Types.Values.Single(t => t.Type.Name == "Lamp");
        Assert.Equal(PropertySourceKind.Computed, lamp.Member("on")!.Source!.Kind);
        Assert.Equal(["P.lamp", "P.lamp.inner"], c.DeviceExports.Instances.Select(i => i.Symbol));
    }

    [Fact]
    public void Device_type_without_selected_instances_is_not_exported()
    {
        var c = Ok(Dimmable + "program P { DimmableLight a; void Takt() { } }");
        Assert.Single(c.DeviceExports.Types);
        Assert.True(c.DeviceExports.IsEmpty);
    }

    [Fact]
    public void Program_without_devices_has_an_empty_model()
    {
        var c = Ok(Prog("x = !x;", "[Public] bool x;"));
        Assert.Empty(c.DeviceExports.Types);
        Assert.True(c.DeviceExports.IsEmpty);
    }

    [Fact]
    public void Profile_table_maps_attributes_and_platforms()
    {
        Assert.Equal("light", DeviceProfiles.ForHaAttribute("HaLight")!.Name);
        Assert.Equal("cover", DeviceProfiles.ForHaAttribute("HaCover")!.Name);
        Assert.Null(DeviceProfiles.ForHaAttribute("HaSwitch"));
        Assert.Equal("cover", HaCatalog.Platform(HaPlatform.Cover));
        Assert.True(DeviceProfiles.Find("light")!.Property("on")!.Required);
        Assert.False(DeviceProfiles.Find("light")!.Property("brightness")!.Required);
    }

    private const string On = """[Control("on")] bool On { get => s; set => s = value; } bool s;""";

    private static string LightType(string members, string device = "[Device(\"light\")]") => $"{device} type L {{ {members} }}";

    public static SemanticErrorTests.ErrorCases Cases => new()
    {
        // ---- TK5002 targets
        { "Device on a program", "[Device(\"light\")] program P { void Takt() { } }", "TK5002", "Device" },
        { "Status on a field", LightType(On + " [Status(\"on\")] bool x;") + Prog(""), "TK5002", "Status" },
        { "Command on a property", LightType(On + " [Command(\"on\")] bool X => s;") + Prog(""), "TK5002", "Command" },
        { "Web on a reference member", LightType(On) + Prog("", "[Web] ref L r;"), "TK5002", "Web" },
        { "Web on a global", LightType(On) + "[Web] global bool g;" + Prog(""), "TK5002", "Web" },
        { "HaCover on a global", "[HaCover(Name = \"A\", Id = \"a\")] global int g;" + Prog(""), "TK5002", "HaCover" },

        // ---- TK5007 arguments
        { "Device without profile", LightType(On, "[Device]") + Prog(""), "TK5007", "Device]" },
        { "Device with two profiles", LightType(On, "[Device(\"light\", \"cover\")]") + Prog(""), "TK5007", "Device(" },
        { "Device unknown strategy", LightType(On, "[Device(\"light\", Strategy = \"half\")]") + Prog(""), "TK5007", "\"half\"" },
        { "Device unknown argument", LightType(On, "[Device(\"light\", Speed = 1)]") + Prog(""), "TK5007", "Speed" },
        { "property name with upper case", LightType(On + " [Control(\"Brightness\")] byte B { get => b; set => b = value; } byte b;") + Prog(""), "TK5007", "\"Brightness\"" },
        { "property without name", LightType("[Control] bool On { get => s; set => s = value; } bool s;") + Prog(""), "TK5007", "Control]" },
        { "command with Min", "[Device(\"cover\")] type B { [Status(\"position\")] byte P => p; byte p; [Command(\"open\", Min = 1)] void Open() { } }" + Prog(""), "TK5007", "Min" },
        { "Min not a number", LightType(On + " [Control(\"brightness\", Min = \"0\")] byte B { get => b; set => b = value; } byte b;") + Prog(""), "TK5007", "\"0\"" },
        { "Segment not a name", LightType(On + " [Control(\"brightness\", Segment = \"Slow\")] byte B { get => b; set => b = value; } byte b;") + Prog(""), "TK5007", "\"Slow\"" },
        { "Web positional argument", LightType(On) + Prog("", "[Web(\"x\")] L l;"), "TK5007", "\"x\"" },
        { "Web Id with upper case", LightType(On) + Prog("", "[Web(Id = \"Kitchen\")] L l;"), "TK5007", "\"Kitchen\"" },
        { "HaCover without Id", "[Device(\"cover\")] type B { [Status(\"position\")] byte P => p; byte p; }" + Prog("", "[HaCover(Name = \"A\")] B b;"), "TK5007", "HaCover(" },
        { "property attributes combined", LightType("[Status(\"on\"), Control(\"on\")] bool On { get => s; set => s = value; } bool s;") + Prog(""), "TK5007", "Control(\"on\")]" },

        // ---- TK5011 HA attribute and profile
        { "HaCover on a light", LightType(On) + Prog("", "[HaCover(Name = \"A\", Id = \"a\")] L l;"), "TK5011", "HaCover" },
        { "HaLight on a cover", "[Device(\"cover\")] type B { [Status(\"position\")] byte P => p; byte p; }" + Prog("", "[HaLight(Name = \"A\", Id = \"a\")] B b;"), "TK5011", "HaLight" },
        { "HaCover on a type without Device", "type B { byte p; }" + Prog("", "[HaCover(Name = \"A\", Id = \"a\")] B b;"), "TK5011", "HaCover" },
        { "HaLight on an array of devices", LightType(On) + Prog("", "[HaLight(Name = \"A\", Id = \"a\")] L[2] l;"), "TK5011", "HaLight" },

        // ---- TK5013 device type
        { "unknown profile", LightType(On, "[Device(\"lamp\")]") + Prog(""), "TK5013", "\"lamp\"" },
        { "missing required property", LightType("bool s;") + Prog(""), "TK5013", "Device" },

        // ---- TK5014 properties
        { "property without Device", "type L { " + On + " }" + Prog(""), "TK5014", "Control" },
        { "duplicate property", LightType(On + " [Control(\"on\")] bool On2 { get => s; set => s = value; }") + Prog(""), "TK5014", "\"on\"", 2 },
        { "property not in profile", LightType(On + " [Status(\"power\")] float P => 0.0;") + Prog(""), "TK5014", "\"power\"" },
        { "command used as a state property", "[Device(\"cover\")] type B { [Status(\"position\")] byte P => p; byte p; [Status(\"open\")] bool O => true; }" + Prog(""), "TK5014", "\"open\"" },
        { "state property used as a command", LightType(On + " [Command(\"brightness\")] void B() { }") + Prog(""), "TK5014", "\"brightness\"" },
        { "status where control is required", LightType("[Status(\"on\")] bool On => s; bool s;") + Prog(""), "TK5014", "Status" },
        { "wrong property type", LightType("[Control(\"on\")] byte On { get => s; set => s = value; } byte s;") + Prog(""), "TK5014", "\"on\"" },
        { "brightness of float", LightType(On + " [Control(\"brightness\")] float B { get => b; set => b = value; } float b;") + Prog(""), "TK5014", "\"brightness\"" },
        { "Control without setter", LightType("[Control(\"on\")] bool On => s; bool s;") + Prog(""), "TK5014", "Control" },
        { "unit on bool", LightType("[Control(\"on\", Unit = \"x\")] bool On { get => s; set => s = value; } bool s;") + Prog(""), "TK5014", "Control" },
        { "command returns a value", "[Device(\"cover\")] type B { [Status(\"position\")] byte P => p; byte p; [Command(\"open\")] bool Open() { return true; } }" + Prog(""), "TK5014", "\"open\"" },
        { "command parameter count", "[Device(\"cover\")] type B { [Status(\"position\")] byte P => p; byte p; [Command(\"stop\")] void Stop(int x) { } }" + Prog(""), "TK5014", "\"stop\"" },
        { "set_position without parameters", "[Device(\"cover\")] type B { [Status(\"position\")] byte P => p; byte p; [Command(\"set_position\")] void S() { } }" + Prog(""), "TK5014", "\"set_position\"" },
        { "command parameter type", "[Device(\"cover\")] type B { [Status(\"position\")] byte P => p; byte p; [Command(\"set_position\")] void S(bool x) { } }" + Prog(""), "TK5014", "x)" },
        { "command parameter by reference", "[Device(\"cover\")] type B { [Status(\"position\")] byte P => p; byte p; [Command(\"set_position\")] void S(ref byte x) { } }" + Prog(""), "TK5014", "x)" },

        // ---- TK5015 ranges
        { "Max out of byte", LightType(On + " [Control(\"brightness\", Max = 300)] byte B { get => b; set => b = value; } byte b;") + Prog(""), "TK5015", "Control(\"brightness\"" },
        { "negative Min of byte", LightType(On + " [Control(\"brightness\", Min = -1)] byte B { get => b; set => b = value; } byte b;") + Prog(""), "TK5015", "Control(\"brightness\"" },
        { "fractional Max of integer", LightType(On + " [Control(\"brightness\", Max = 10.5)] byte B { get => b; set => b = value; } byte b;") + Prog(""), "TK5015", "Control(\"brightness\"" },
        { "Min greater than Max", LightType(On + " [Control(\"brightness\", Min = 50, Max = 10)] byte B { get => b; set => b = value; } byte b;") + Prog(""), "TK5015", "Control(\"brightness\"" },
        { "Min on bool", LightType("[Control(\"on\", Min = 0)] bool On { get => s; set => s = value; } bool s;") + Prog(""), "TK5014", "Control" },

        // ---- TK5016 instances
        { "Web on a type without Device", "type T { int x; }" + Prog("", "[Web] T t;"), "TK5016", "Web" },
        { "Web on a scalar", Prog("", "[Web] bool b;"), "TK5016", "Web" },
        { "Web id collision", LightType(On) + Prog("", "[Web(Id = \"a\")] L x; [Web(Id = \"a\")] L y;"), "TK5016", "y;" },
        { "Web id repeated by a second owner", LightType(On) + "type Room { [Web(Id = \"k\")] L l; }" + Prog("", "Room a; Room b;"), "TK5016", "l; }" },
        { "explicit Web id on an array", LightType(On) + Prog("", "[Web(Id = \"a\")] L[2] l;"), "TK5016", "Web" },
        { "segment conflict", LightType(On) + Prog("", "[Web(Segment = \"fast\"), HaLight(Name = \"A\", Id = \"a\", Segment = \"slow\")] L l;"), "TK5016", "HaLight" },

        // ---- TK5010 entity ids across legacy and profile bindings
        { "profile and legacy entity id", LightType(On) + Prog("", "[HaSwitch(Name = \"S\", Id = \"a\")] bool s; [HaLight(Name = \"A\", Id = \"a\")] L l;"), "TK5010", "l;" },
        { "two profile entities", LightType(On) + Prog("", "[HaLight(Name = \"A\", Id = \"a\")] L x; [HaLight(Name = \"B\", Id = \"a\")] L y;"), "TK5010", "y;" },

        // ---- negative controls
        { "cover with status and control properties", "[Device(\"cover\")] type B { [Control(\"position\", Max = 100)] byte P { get => p; set => p = value; } byte p; [Command(\"set_position\")] void S(byte position) { p = position; } }" + Prog("", "[Web, HaCover(Name = \"A\", Id = \"a\")] B b;"), "", "", 0 },
        { "Public stays independent", LightType(On + " [Public] bool extra;") + Prog("", "[Web] L l;"), "", "", 0 },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Reports_error(string name, string source, string code, string at, int occurrence)
    {
        _ = name;
        if (occurrence == 0)
        {
            Ok(source);
            return;
        }

        Expect(source, code, at, occurrence);
    }
}
