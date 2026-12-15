using Astra.Mixin;
using Climb;

[Mixin(typeof(ScoreCard), Id = "climb.event", Priority = 20)]
public static class EventRules
{
    [WrapMethod(nameof(ScoreCard.Record))]
    public static int Guard(ScoreCard self, int[] board, int lane, int gems,
        Func<ScoreCard, int[], int, int, int> next)
        => gems <= 0 ? 0 : next(self, board, lane, gems);

    [ModifyArray(nameof(ScoreCard.Record), typeof(int[]), ArrayAccess.Write)]
    public static int LaneBonus(int[] board, int lane, int value) => value + lane;

    [ModifyArray(nameof(ScoreCard.Record), typeof(int[]), ArrayAccess.Read)]
    public static int Display(int value) => value * 2;
}
