using Beacon;

Console.WriteLine($"board={Board.Total()} kiosk={Kiosk.Total()}");

namespace Beacon
{
    public static class Tickets
    {
        public static int Line(int amount) => amount;
    }

    public static class Board
    {
        public static int Total() => Tickets.Line(10) + Tickets.Line(20);
    }

    public static class Kiosk
    {
        public static int Total() => Tickets.Line(10) + Tickets.Line(20);
    }
}
