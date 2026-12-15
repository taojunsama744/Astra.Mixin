using Transit;

Console.WriteLine($"total={TicketDesk.Batch()}");

namespace Transit
{
    public static class TicketDesk
    {
        public static int Batch() => Order(2) + Order(3)
#if RENAMED
            + Order(1)
#endif
            ;

        private static int Order(int riders)
        {
#if RENAMED
            return Fare(riders);
#elif MISSING
            return riders * 5;
#else
            return Quote(riders);
#endif
        }

        // This unrelated overload exists in all four builds.
        public static int Quote(string zone) => zone.Length;

#if !RENAMED && !MISSING
        public static int Quote(int riders) => riders * 5;
#endif
#if RENAMED || BOTH
        public static int Fare(int riders) => riders * 5;
#endif
    }
}
