namespace Astra.Mixin;

/// <summary>Per-handler control. Cancellation skips all later handlers for the invocation.</summary>
public class CallbackInfo(bool cancellable)
{
    /// <summary>Create a callback with an explicit ID and injection point.</summary>
    public CallbackInfo(bool cancellable, string id, At point) : this(cancellable)
    {
        Id = id;
        Point = point;
    }

    /// <summary>The explicit callback ID or, by default, the name of the target method.</summary>
    public string Id { get; } = "";
    /// <summary>Where this handler runs in the target method.</summary>
    public At Point { get; } = At.Head;
    /// <summary>Whether the handler may end this invocation early.</summary>
    public bool Cancellable { get; } = cancellable;
    /// <summary>Whether this handler has requested an early return.</summary>
    public bool IsCancelled { get; private set; }

    /// <summary>Stop the current invocation. Throws if the handler does not allow cancellation.</summary>
    public void Cancel()
    {
        if (!Cancellable)
            throw new InvalidOperationException("This handler must declare Cancellable = true to cancel.");
        IsCancelled = true;
    }
}

/// <summary>Control an invocation that returns a value. At a normal exit the current result includes earlier edits.</summary>
public sealed class CallbackInfo<T> : CallbackInfo
{
    private T _value;
    private readonly bool _cancelOnSet;

    /// <summary>Create an entry callback with a default result.</summary>
    public CallbackInfo(bool cancellable) : this(cancellable, "") { }

    /// <summary>Create an entry callback with a public identifier.</summary>
    public CallbackInfo(bool cancellable, string id) : base(cancellable, id, At.Head)
    {
        _cancelOnSet = true;
        _value = default!;
    }

    /// <summary>Create a return callback carrying the current result. Assignments continue the chain.</summary>
    public CallbackInfo(T result, bool cancellable) : this(result, cancellable, "", At.Return, false) { }

    /// <summary>Create a result callback for a specific point with an explicit assignment policy.</summary>
    public CallbackInfo(T result, bool cancellable, string id, At point, bool cancelOnSet) : base(cancellable, id, point)
    {
        _value = result;
        _cancelOnSet = point == At.Head || cancelOnSet;
    }

    /// <summary>A Head assignment cancels the body. At an exit it continues the chain unless CancelOnSet is enabled.</summary>
    public T ReturnValue
    {
        get => _value;
        set
        {
            if (_cancelOnSet) Cancel();
            _value = value;
        }
    }

    /// <summary>Set the result and stop the callback chain. Requires a cancellable handler.</summary>
    public void CancelWith(T value)
    {
        Cancel();
        _value = value;
    }
}
