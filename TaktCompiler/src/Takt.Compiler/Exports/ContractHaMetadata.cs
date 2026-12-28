namespace Takt.Compiler.Exports;

/// <summary>Device classes of the HA domains understood by the standard contracts.</summary>
internal static class ContractHaMetadata
{
    private static readonly Dictionary<string, string[]> DeviceClasses = new(StringComparer.Ordinal)
    {
        ["binary_sensor"] = ["battery", "battery_charging", "carbon_monoxide", "cold", "connectivity", "door", "garage_door",
            "gas", "glass_break", "heat", "light", "lock", "moisture", "motion", "moving", "occupancy", "opening", "plug",
            "power", "presence", "problem", "running", "safety", "smoke", "sound", "tamper", "update", "vibration", "window"],
        ["cover"] = ["awning", "blind", "curtain", "damper", "door", "garage", "gate", "shade", "shutter", "window"],
        ["switch"] = ["outlet", "switch"],
        ["button"] = ["identify", "restart", "update"],
        ["valve"] = ["water", "gas"],
        ["light"] = [],
        ["fan"] = [],
        ["select"] = [],
        ["climate"] = [],
        ["time"] = [],
        ["date"] = [],
        ["datetime"] = [],
    };

    private static readonly string[] NumericClasses =
    [
        "absolute_humidity", "apparent_power", "aqi", "area", "atmospheric_pressure", "battery", "blood_glucose_concentration",
        "carbon_dioxide", "carbon_monoxide", "conductivity", "current", "data_rate", "data_size", "distance", "duration",
        "energy", "energy_distance", "energy_storage", "frequency", "gas", "humidity", "illuminance", "irradiance",
        "moisture", "monetary", "nitrogen_dioxide", "nitrogen_monoxide", "nitrous_oxide", "ozone", "ph", "pm1", "pm25",
        "pm4", "pm10", "power", "power_factor", "precipitation", "precipitation_intensity", "pressure", "reactive_energy",
        "reactive_power", "signal_strength", "sound_pressure", "speed", "sulphur_dioxide", "temperature", "volatile_organic_compounds",
        "volatile_organic_compounds_parts", "voltage", "volume", "volume_flow_rate", "volume_storage", "water", "weight", "wind_speed",
    ];

    public static bool AcceptsDeviceClass(EntityContract contract, string deviceClass)
    {
        if (contract.HaDomain is null) return true;
        if (contract.HaDomain is "sensor" or "number")
        {
            return contract.Properties.GetValueOrDefault("Value")?.Type switch
            {
                ContractValueType.Enum => contract.HaDomain == "sensor" && deviceClass == "enum",
                ContractValueType.Integer or ContractValueType.Number => NumericClasses.Contains(deviceClass),
                ContractValueType.Duration => deviceClass == "duration",
                _ => false,
            };
        }

        return !DeviceClasses.TryGetValue(contract.HaDomain, out var classes) || classes.Contains(deviceClass);
    }

    public static bool AcceptsStateClass(EntityContract contract, string stateClass) =>
        contract.HaDomain == "sensor" && contract.Properties.GetValueOrDefault("Value")?.Type is ContractValueType.Integer or ContractValueType.Number
        && stateClass is "measurement" or "total" or "total_increasing";
}
