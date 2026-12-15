using Library;

var shelf = new Shelf();
shelf.Loan(2);
shelf.Loan(1);
var fees = shelf as IFees;
var loans = shelf as ILoans;
Console.WriteLine($"remaining={shelf.Remaining} fees={fees?.Read() ?? 0} loans={loans?.Read() ?? 0} doubled={loans?[2] ?? 0}");

namespace Library
{
    public interface IFees { int Read(); }
    public interface ILoans { int Read(); int this[int multiplier] { get; } }

    public class Shelf : Inventory
    {
        public bool Loan(int days) => days > 0 && TryTake();
    }
}
