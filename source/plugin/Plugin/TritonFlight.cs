using System;

namespace QS46Vandal
{
    /// <summary>
    /// How far a bolt of the Triton goes: 11,111 m, whatever the aircraft's own speed is. The game ends a bullet by a clock and looks one and a half steps ahead in every step, so speed and clock are fitted for the last look to end just there.
    /// Nothing of Unity in here, the tests run this very file.
    /// </summary>
    internal static class TritonFlight
    {
        /// <summary>m from the outlet; steps of the physics in a second</summary>
        public const float End = 11111f, Rate = 60f;

        /// <summary>
        /// For a bolt that leaves with this speed: the factor for it, at most a quarter of a percent off 1, the clock to hand to the game, and how many times it will look. It looks n times; before the last look it has moved n - 1 steps, and that one goes 1.5 steps on.
        /// </summary>
        public static void Fit(float speed, out float scale, out float timer, out int looks)
        {
            looks = Math.Max(2, (int)Math.Round(End * Rate / speed - .5));
            scale = End * Rate / (looks + .5f) / speed;
            timer = (looks - .5f) / Rate;
        }
    }
}
