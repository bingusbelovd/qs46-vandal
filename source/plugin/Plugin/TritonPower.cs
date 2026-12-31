using System;

namespace QS46Vandal
{
    /// <summary>
    /// The books of the Triton, in kJ of light: the law of HelionPower with other numbers. A capacitor bank that every bolt takes from, a thermal cell that refills it fast as long as it is hot, and the core that melts the cell again, always and by itself.
    /// The module is its own source, the aircraft's supply is never asked. Nothing of Unity in here, the tests run this very file.
    /// </summary>
    internal sealed class TritonPower
    {
        /// <summary>3 MW = fifteen bolts a second of 200 kJ. A full bank is 150 of them, 10 seconds.</summary>
        public const double Bolt = 200.0, FullBank = 30000.0;
        /// <summary>An emptied bank stays locked until it has this much again, thirty bolts, 5 seconds with a hot cell. The lasers of the game have the same rule (Laser.minCharge).</summary>
        public const double Free = 6000.0;
        /// <summary>The cell holds ten banks. kW: Fast from the hot cell, Core from the core alone. Below the share Thin the cell gives less and less.</summary>
        public const double FullCell = 300000.0, Fast = 1200.0, Core = Fast / 9, Thin = .3;

        public double Bank { get; private set; } = FullBank;
        public double Cell { get; private set; } = FullCell;
        public bool Locked { get; private set; }

        /// <summary>Enough for one more bolt?</summary>
        public bool Can => !Locked && Bank >= Bolt;
        public int Bolts => (int)(Bank / Bolt + 1e-9);
        public float BankShare => (float)(Bank / FullBank);
        public float CellShare => (float)(Cell / FullCell);
        /// <summary>1 with a hot cell, less when only a thin rest or the core alone feeds the bank. 0 when the bank is full.</summary>
        public float Flow => Bank >= FullBank ? 0f : (float)(Give(1.0 / 60) / Fast);

        /// <summary>Start of a sortie, and after every rearming.</summary>
        public void Fill() { Bank = FullBank; Cell = FullCell; Locked = false; }

        /// <summary>For tests, shares of 0 to 1.</summary>
        public void Set(double? bank, double? cell)
        {
            if (bank.HasValue) { Bank = FullBank * Math.Min(Math.Max(bank.Value, 0.0), 1.0); Locked = Bank < Bolt; }
            if (cell.HasValue) Cell = FullCell * Math.Min(Math.Max(cell.Value, 0.0), 1.0);
        }

        /// <summary>For one who has joined: what the server's copy had left, and the time since then.</summary>
        public void Learn(double bank, double cell, bool locked, double since)
        {
            Set(bank, cell); Locked |= locked && Bank < Free;
            for (double t = Math.Min(since, 60.0); t > 0.0; t -= Look) Rest(Math.Min(t, Look));
        }

        /// <summary>One bolt leaves and is paid for. True = that was the last one, the bank is locked now.</summary>
        public bool Shoot()
        {
            Bank = Math.Max(Bank - Bolt, 0.0);
            if (Locked || Bank >= Bolt) return false;
            return Locked = true;
        }

        /// <summary>A time step inside a burst: the bank gets nothing, the core works on.</summary>
        public void Fire(double dt) => Cell = Math.Min(FullCell, Cell + Core * dt);

        /// <summary>A time step without fire: cell and core fill the bank, the core melts the cell. True = the lock has just opened.</summary>
        public bool Rest(double dt)
        {
            Charge(dt);
            if (!Locked || Bank < Free) return false;
            Locked = false;
            return true;
        }

        private double Give(double dt) => Math.Min(Math.Max(Fast * Math.Min(1.0, Cell / (Thin * FullCell)), Core), Cell / dt + Core);

        private void Charge(double dt)
        {
            double give = Math.Min(Give(dt) * dt, FullBank - Bank);
            Bank += give;
            Cell = Math.Min(FullCell, Math.Max(0.0, Cell - give + Core * dt));
        }

        private const double Look = .5;
        private readonly double[] asked = { -1.0, -1.0 };
        private float answer;

        /// <summary>The same law counted forward in steps of half a second: so long until the bank is full. This is the number on the HUD.</summary>
        public float SecondsToFull()
        {
            if (Bank >= FullBank) return 0f;
            if (asked[0] == Bank && asked[1] == Cell) return answer;
            double bank = asked[0] = Bank, cell = asked[1] = Cell, t = 0.0;
            while (t < 600.0)
            {
                double flow = Give(Look), give = Math.Min(flow * Look, FullBank - Bank);
                if (Bank + give >= FullBank - 1e-9) { t += give / flow; break; }
                Charge(Look); t += Look;
            }
            Bank = bank; Cell = cell;
            return answer = (float)t;
        }
    }
}
