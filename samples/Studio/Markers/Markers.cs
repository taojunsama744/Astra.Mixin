using Astra.Mixin;
using Studio;

[Mixin(typeof(Session), Id = "studio.markers")]
public static class Markers
{
    [Slice(Id = "opening", FromOwner = typeof(Session), From = nameof(Session.Start),
#if REVIEW
        FromOrdinal = 0,
#endif
        ToOwner = typeof(Session), To = nameof(Session.Pause))]
#if OVERLAP
    [Slice(Id = "encore", FromOwner = typeof(Session), From = nameof(Session.Play), FromOrdinal = 2,
        ToOwner = typeof(Session), To = nameof(Session.Resume))]
#elif REVERSED
    [Slice(Id = "encore", FromOwner = typeof(Session), From = nameof(Session.Stop),
        ToOwner = typeof(Session), To = nameof(Session.Resume))]
#else
    [Slice(Id = "encore", FromOwner = typeof(Session), From = nameof(Session.Resume),
        ToOwner = typeof(Session), To = nameof(Session.Stop))]
#endif
    [Inject(nameof(Session.Record), At.Invoke, Owner = typeof(Session), Member = nameof(Session.Play),
        Slice = "opening", Shift = Shift.After, CaptureInstance = true, Require = 3)]
    [AlsoAt(At.Invoke, Owner = typeof(Session), Member = nameof(Session.Play), Slice = "encore")]
    public static void Mark(Session session) => session.Marked = session.Marked * 10 + session.Last;
}
