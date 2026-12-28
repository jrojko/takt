"""Configuration shared by the Takt integration."""

from homeassistant.const import Platform

DOMAIN = "takt"
PLATFORMS = [
    Platform.SENSOR, Platform.BINARY_SENSOR, Platform.LIGHT, Platform.SWITCH, Platform.BUTTON, Platform.COVER,
    Platform.NUMBER, Platform.SELECT, Platform.TIME, Platform.DATE, Platform.DATETIME, Platform.CLIMATE, Platform.FAN, Platform.VALVE,
]
SERVICE_WRITE_BLOCK = "write_block"
CONF_CATALOG_PATH = "catalog_path"
CONF_PUB_PATH = "pub_path"
CONF_STATION = "station"
CONF_SCAN_INTERVAL = "scan_interval"
DEFAULT_PORT = 61682
DEFAULT_STATION = 1
DEFAULT_SCAN_INTERVAL = 5
# catalog_path/pub_path: only entries created before 0.6 (files copied into the HA configuration);
# new entries download //TAKT/ENTITIES.JSN and //TAKT/VAR.PUB from the PLC (D-095)

