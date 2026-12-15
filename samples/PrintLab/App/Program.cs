using PrintLab;

var desk = new PrintDesk();
int total = desk.Quote(8);
Console.WriteLine($"copies={desk.Copies} rate={desk.Rate} total={total} calls={desk.Calls}");

namespace PrintLab
{
    public sealed class PrintDesk
    {
        public int Copies { get; private set; }
        public int Rate { get; private set; }
        public int Calls { get; private set; }
        public int CreditsEarned { get; private set; }

        public int Quote(int copies)
        {
            int credits;
#if CHANGED
            const int perCredit = 2;
#else
            const int perCredit = 4;
#endif
#if PARTIAL
            if (copies >= perCredit)
#endif
            {
                credits = copies / perCredit;
                Limit(ref credits);
                CreditsEarned += credits;
            }
            return Charge(copies, 6);
        }

        private static void Limit(ref int credits) => credits = Math.Clamp(credits, 0, 5);

        private int Charge(int copies, int rate)
        {
            Copies = copies;
            Rate = rate;
            Calls++;
            return copies * rate;
        }
    }
}
