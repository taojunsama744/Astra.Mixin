using Climb;

int gems = args.Length == 0 ? 5 : int.Parse(args[0]);
var card = new ScoreCard();
int[] board = [0, 0];
int shown = card.Record(board, 1, gems);
Console.WriteLine($"gems={gems} saved={board[1]} shown={shown} rounds={card.Rounds}");

namespace Climb
{
    public sealed class Round(int gems, int factor)
    {
        public int Points { get; } = gems * factor;
    }

    public sealed class ScoreCard
    {
        public int Rounds { get; private set; }

        public int Record(int[] board, int lane, int gems)
        {
            Rounds++;
            var round = new Round(gems, 3);
            board[lane] = round.Points;
            return board[lane];
        }
    }
}
