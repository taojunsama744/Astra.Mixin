using Ledger;

var a = new Account();
var b = new Account();
Console.WriteLine($"A={a.Earn(10)},{a.Earn(10)} B={b.Earn(10)} balances={a.Balance},{b.Balance}");

namespace Ledger
{
    public sealed class Account
    {
        private int _points;
        public int Balance => _points;
        public int Earn(int points) => _points += points;
        private int Bonus(int visit) => 2 * visit;
    }
}
