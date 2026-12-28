using Takt.Backend.XPro;
using Takt.Compiler.IR;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

public class NominalTypeTests : SemanticTestBase
{
    [Fact]
    public void Typedef_and_alias_preserve_identity_in_constant_expressions()
    {
        Ok(Prog("", top: """
            alias Real = float;
            typedef Real Celsius;
            alias Degrees = Celsius;
            typedef double Voltage;
            typedef word Status;
            static assert(sizeof(Celsius) == sizeof(float));
            static assert((Celsius)1.5 + (Degrees)2.0 == (Celsius)3.5);
            static assert((Celsius)3 - (Degrees)2 in ((Celsius)0)..(Celsius)1);
            static assert((Degrees)3 in [(Celsius)2, (Celsius)3]);
            static assert((Voltage)16777217.0 > (Voltage)16777216.0);
            static assert((Status)3 == (Status)((word)3));
            """));
    }

    [Fact]
    public void Typedef_rejects_implicit_retagging_and_incompatible_signatures()
    {
        const string types = "typedef float Celsius; typedef float Pascal;";
        Expect(Prog("var temperature = (Celsius)0; temperature = pressure;", "Pascal pressure;", types), "TK2001", "pressure;", 2);
        Expect(Prog("float raw = temperature;", "Celsius temperature;", types), "TK2001", "temperature;", 2);
        Expect(Prog("temperature = (Celsius)pressure;", "Celsius temperature; Pascal pressure;", types), "TK2023", "(Celsius)pressure");
        Expect(Prog("bool equal = temperature == pressure;", "Celsius temperature; Pascal pressure;", types), "TK2002", "temperature ==");
        Expect(Prog("Set(pressure);", "Pascal pressure; void Set(Celsius value) {}", types), "TK2001", "pressure)");
        Expect(Prog("ref Celsius local = &pressure;", "Pascal pressure;", types), "TK3004", "&pressure");
        Expect(Prog("", top: types + " interface I { Celsius Read(); } type Sensor : I { Pascal Read() { return (Pascal)0; } }"),
            "TK2006", "Read()", 2);
        Expect(Prog("", top: "typedef bool Invalid;"), "TK2062", "bool");
        Expect(Prog("var sum = (RoomId)255 + (RoomId)1;", top: "typedef byte RoomId;"), "TK2004", "(RoomId)255");
    }

    [Fact]
    public void Typedef_erases_to_the_underlying_type_in_xpro_and_iec_interfaces()
    {
        var compilation = Ok(Prog("""
            float raw = (float)(samples[0]);
            current = (Celsius)raw;
            Bump(ref samples[0]);
            current = reader.Read();
            captured = BIGVALUE;
            """, """
            [Public, HaSensor(Name = "Temperature", Id = "temperature", Unit = "°C")]
            Celsius current = (Celsius)19.0;
            Celsius[2] samples = [(Celsius)17.0, (Celsius)18.0];
            Sensor source = { storage = &samples[0] };
            Reader reader = { target = &source };
            Measured captured;
            void Bump(ref Degrees value) { value = value + (Degrees)1; }
            """, """
            typedef float Celsius;
            alias Degrees = Celsius;
            typedef double Measured;
            extern Measured BIGVALUE;
            interface IThermometer { Celsius Read(); }
            type Sensor : IThermometer {
                ref Degrees storage;
                Celsius Read() { return storage; }
            }
            type Reader {
                ref IThermometer target;
                Celsius Read() { return target.Read(); }
            }
            [IecExport] type Exported { Celsius temperature; void Takt() {} }
            """));
        var result = XProBackend.Build(compilation, "NominalTypes", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var module = result.Module!;
        Assert.Equal(IrTypes.Float, Assert.Single(module.Publics, c => c.Public).Type);
        Assert.Equal(new IrArrayType(IrTypes.Float, 2), module.Structs.Single(s => s.Name == "P").Fields.Single(f => f.Name == "samples").Type);
        Assert.Equal(new IrPointerType(IrTypes.Float), module.Structs.Single(s => s.Name == "Sensor").Fields.Single(f => f.Name == "storage").Type);
        Assert.Equal(IrTypes.Float, Assert.Single(Assert.Single(module.Interfaces).Methods).ReturnType);
        var entry = module.Functions.Single(f => f.Name == "P.Takt").Body;
        Assert.IsType<IrLoad>(Assert.Single(entry.OfType<IrAssign>(), s => s.Target is IrLocalPlace { Name: "raw" }).Value);
        Assert.Contains(entry.OfType<IrAssign>(), s => s.Value is IrLoad { Place: IrExternPlace { Type: var type } } && type == IrTypes.Double);
        Assert.Contains("temperature : REAL", result.IecAdapters);
    }
}
