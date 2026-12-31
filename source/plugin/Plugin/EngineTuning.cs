namespace QS46Vandal
{
    /// <summary>
    /// What tells the three engines apart in flight. Dry thrust is the same for all of them (JetUnit.BySpeed): an upgrade is faster only while its burner burns, and pays for that in fuel and heat.
    /// The numbers come from the propulsion study of 1.6.0 (level speed, fuel, reach and turns worked out for each engine at five heights).
    /// </summary>
    internal sealed class EngineTuning
    {
        /// <summary>
        /// Lever, as on the fighters of the game: up to here dry thrust, a small step on which nothing happens, then the burner up to the end. No detent, the game has none either.
        /// </summary>
        public const float DryEnd = 0.88f, BurnerFrom = 0.9f;
        /// <summary>Per second: how fast the flame follows the lever.</summary>
        public const float Smoothing = 2f;

        /// <summary>A burner behind the turbine. Whether it may be lit is decided in Conversion.Step.</summary>
        public bool Burner { get; private set; }
        /// <summary>kg/s for each engine: idle, full dry thrust, and what the burner takes on top.</summary>
        public float FuelMin { get; private set; }
        public float FuelMax { get; private set; }
        public float FuelBurn { get; private set; }
        /// <summary>Heat for the seekers in the game's own measure, for each engine: idle, full dry thrust, and what the burner adds.</summary>
        public float IrMin { get; private set; } = 1.5f;
        public float IrMax { get; private set; } = 3.5f;
        public float IrBurn { get; private set; }
        /// <summary>Degrees by which the nozzle turns up and down, for pitch and roll together. 0 = fixed.</summary>
        public float Vector { get; private set; }
        /// <summary>What the flight computer allows while the jets push (Laws.Limits): g, and degrees of incidence below the corner speed.</summary>
        public float GLimit { get; private set; } = 8f;
        public float Alpha { get; private set; } = 15f;
        /// <summary>Mach: where the drag of thick wings and round nacelles begins to climb, and where all of it is there (Conversion.Wall). It keeps a dive within what the engine reaches in level flight and a little more.</summary>
        public float WallFrom { get; private set; } = 0.6f;
        public float WallFull { get; private set; } = 0.92f;
        /// <summary>m/s: the instruments warn from here on.</summary>
        public float Overspeed { get; private set; } = 236f;
        /// <summary>km of the way home for each kg of fuel, at the speed the AI cruises with; a third is kept back.</summary>
        public float KmPerKg { get; private set; }

        /// <summary>The engine of 1.5: 650 km/h and nothing on top. 236 m/s is a good third over its top speed, only a dive gets there.</summary>
        public static readonly EngineTuning Standard = new EngineTuning { FuelMin = 0.06f, FuelMax = 0.58f, KmPerKg = 0.18f };

        /// <summary>The top speed of 1.4.1, about 1,310 km/h at 1,500 m. With the burner full on both engines take 7.4 kg/s: a full tank lasts four and a half minutes.</summary>
        public static readonly EngineTuning Afterburner = new EngineTuning
        {
            Burner = true, FuelMin = 0.06f, FuelMax = 0.70f, FuelBurn = 3.0f, IrBurn = 3f, KmPerKg = 0.15f,
            WallFrom = 1.28f, WallFull = 1.6f, Overspeed = 385f,
        };

        /// <summary>The same speed for half the fuel, less than Standard takes without the burner, and nozzles that turn.</summary>
        public static readonly EngineTuning Economizer = new EngineTuning
        {
            Burner = true, FuelMin = 0.05f, FuelMax = 0.45f, FuelBurn = 1.4f, IrMax = 3f, IrBurn = 2f, KmPerKg = 0.23f,
            WallFrom = 1.28f, WallFull = 1.6f, Overspeed = 385f, Vector = 6f, GLimit = 9f, Alpha = 17f,
        };

        public static EngineTuning Of(EngineKind kind) => kind == EngineKind.Afterburner ? Afterburner : kind == EngineKind.Economizer ? Economizer : Standard;
    }
}
