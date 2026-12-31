namespace DeviceMaster.Core.Devices;

/// <summary>A positively identified device model.</summary>
/// <param name="SupportPlanned">Only devices with this flag may ever be written to (safety rule).</param>
public sealed record KnownDevice(UsbId Id, DeviceKind Kind, string Name, bool SupportPlanned, string? Notes = null);

/// <summary>
/// Single source of truth for VID/PID identification. The safety rule "no writes to devices
/// we haven't positively identified" is enforced through <see cref="IsWriteAllowed"/> — every
/// protocol layer must gate its writes on it.
/// Entries whose notes start with * have been verified against real hardware
/// (see docs/SUPPORTED-DEVICES.md).
/// </summary>
public static class KnownDeviceRegistry
{
    public const ushort CorsairVid = 0x1B1C;
    public const ushort LianLiClassicVid = 0x0CF2;

    private static readonly Dictionary<UsbId, KnownDevice> Entries = new[]
    {
        // ---- Corsair iCUE LINK ----
        Entry(0x1B1C, 0x0C3F, DeviceKind.CorsairLinkHub, "Corsair iCUE LINK System Hub", supportPlanned: true,
            "*Composite HID, 2 interfaces. Speed/sensors: FanControl.CorsairLink; RGB: OpenLinkHub."),

        // ---- Lian Li SL V3 wireless ecosystem ----
        Entry(0x0416, 0x8040, DeviceKind.LianLiSlv3Controller, "Lian Li SL V3 wireless TX (SLV3TX)", supportPlanned: true,
            "*WinUSB. Nuvoton MCU. Protocol needs Stage 1 research — not covered by OpenRGB's Uni Hub code."),
        Entry(0x0416, 0x8041, DeviceKind.LianLiSlv3Controller, "Lian Li SL V3 wireless RX (SLV3RX)", supportPlanned: true,
            "*WinUSB. Nuvoton MCU."),

        // ---- Classic wired Lian Li Uni hubs (VID/PIDs from OpenRGB; recognized, not implemented) ----
        Entry(0x0CF2, 0x7750, DeviceKind.LianLiUniHub, "Lian Li Uni Hub SL", supportPlanned: false),
        Entry(0x0CF2, 0xA100, DeviceKind.LianLiUniHub, "Lian Li Uni Hub AL", supportPlanned: false),
        Entry(0x0CF2, 0xA102, DeviceKind.LianLiUniHub, "Lian Li Uni Hub SL Infinity", supportPlanned: false),
        Entry(0x0CF2, 0xA103, DeviceKind.LianLiUniHub, "Lian Li Uni Hub SL V2", supportPlanned: false),
        Entry(0x0CF2, 0xA104, DeviceKind.LianLiUniHub, "Lian Li Uni Hub AL V2", supportPlanned: false),

        // ---- Turzx / Turing smart screen ----
        // NB: CA88 is only the panel's STANDBY/CONTROL port. Its protocol lives on a second,
        // gadget-serial DATA port (0525:A4A7 / serial 20080411 / 1D6B:0121|0106); TurzxScreen
        // opens that one, authorised by this CA88 identity being co-present. See docs.
        Entry(0x1A86, 0xCA88, DeviceKind.TurzxScreen, "Turzx/Turing 8.8\" smart screen", supportPlanned: true,
            "*USB serial (usbser), serial string CT88INCH — standby/control port. Protocol (rev_c REV_8INCH) "
            + "runs on the paired 0525:A4A7 gadget-serial DATA port; verified live (rom 1.90)."),

        // Hardware revision V1.x: one vendor-specific USB interface (bulk 0x01/0x81), DES-encrypted
        // 512-byte commands + JPEG frames (#102). VID 1CBE is shared (Lian Li SL V3 fans use it too),
        // so the transports also require the product string "TURZX1.0" before opening it.
        Entry(0x1CBE, 0x0088, DeviceKind.TurzxScreen, "Turzx/Turing 8.8\" smart screen (V1.x, USB)", supportPlanned: true,
            "USB vendor class, product string TURZX1.0, bulk EP 0x01/0x81. Protocol: phstudy/turing-smart-screen-cli "
            + "(MIT): DES-CBC \"slv3tuzx\" command blocks, JPEG frames (cmd 101). Linux usbfs, Windows WinUSB."),

        // ---- ASUS Aura (motherboard RGB) ----
        Entry(0x0B05, 0x19AF, DeviceKind.MotherboardRgbController, "ASUS Aura LED Controller", supportPlanned: true,
            "*HID, 65-byte reports (0xEC prefix). Mainboard-class protocol (OpenRGB AuraMainboardController)."),

        // ---- VKB joysticks (LED overrides only; volatile until power-cycle) ----
        Entry(0x231D, 0x0200, DeviceKind.PeripheralLights, "VKB Gladiator NXT EVO (right)", supportPlanned: true,
            "HID feature report 0x59 (129 B) LED overrides — pyvkb vkb/led.py protocol."),
        Entry(0x231D, 0x0201, DeviceKind.PeripheralLights, "VKB Gladiator NXT EVO (left)", supportPlanned: true,
            "HID feature report 0x59 (129 B) LED overrides — pyvkb vkb/led.py protocol."),

        // ---- Elgato Wave Neo (mic light; through Elgato's USB audio driver API) ----
        Entry(0x0FD9, 0x0098, DeviceKind.PeripheralLights, "Elgato Wave Neo", supportPlanned: true,
            "USB audio class, Elgato (Thesycon) driver. Light level: GET_MEM/SET_MEM 0x85/0x05 to entity 0x33, "
            + "19-byte block, bytes 16-17 = LED level (captured from Wave Link, #76). Never vendor requests (DFU)."),

        // ---- MSI Mystic Light (motherboard RGB) ----
        // 0076 is shared by several Mystic Light generations: MysticLightController only drives
        // the 761-byte protocol, gated on the report descriptor and a tested board name too.
        Entry(0x0DB0, 0x0076, DeviceKind.MotherboardRgbController, "MSI Mystic Light controller", supportPlanned: true,
            "HID feature reports. 761-byte protocol (X870/B850/Z890; OpenRGB MSIMysticLight761Controller): 0x50 setup, 0x51 per header."),
    }.ToDictionary(d => d.Id);

    private static readonly Dictionary<ushort, string> VendorNames = new()
    {
        [0x1B1C] = "Corsair",
        [0x0CF2] = "Lian Li",
        [0x0416] = "Nuvoton (Lian Li SL V3 TX/RX)",
        [0x1CBE] = "TI Luminary (Lian Li SL V3 fan, Turzx 8.8\" V1.x screen)",
        [0x1A86] = "WCH/QinHeng (Turzx serial bridge)",
        [0x0B05] = "ASUS",
        [0x0DB0] = "MSI",
        [0x231D] = "VKB",
        [0x0FD9] = "Elgato",
    };

    public static KnownDevice? Identify(UsbId id) => Entries.GetValueOrDefault(id);

    public static string? VendorName(ushort vid) => VendorNames.GetValueOrDefault(vid);

    /// <summary>Safety gate: writes are only ever allowed to positively identified, planned-support devices.</summary>
    public static bool IsWriteAllowed(UsbId id) => Identify(id) is { SupportPlanned: true };

    public static IReadOnlyCollection<KnownDevice> All => Entries.Values;

    private static KnownDevice Entry(ushort vid, ushort pid, DeviceKind kind, string name, bool supportPlanned, string? notes = null)
        => new(new UsbId(vid, pid), kind, name, supportPlanned, notes);
}
