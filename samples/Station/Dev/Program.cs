using Station;

var desk = new TicketDesk();
Console.WriteLine($"fare={desk.Quote(3)} code={desk.Quote("XZ")}");

namespace Station
{
    public sealed class TicketDesk
    {
        public int Rate = 4;
        public int Quote(int trips) => Rate * trips;
        public int Quote(string code) => 100 + code.Length;
        public static int Discount(TicketDesk desk) => desk.Rate / 2;
    }
}
