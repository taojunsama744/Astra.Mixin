using Astra.Mixin;
using Climb;

[Mixin(typeof(ScoreCard), Id = "climb.bonus", Priority = 10)]
public static class Bonus
{
    [WrapMethod(nameof(ScoreCard.Record))]
    public static int Finish(ScoreCard self, int[] board, int lane, int gems,
        Func<ScoreCard, int[], int, int, int> next) => next(self, board, lane, gems) + 5;

    [ModifyArgs(nameof(ScoreCard.Record), typeof(Round), Constructors.Instance)]
    public static void Boost(ref int gems, ref int factor)
    {
        gems++;
        factor++;
    }
}
