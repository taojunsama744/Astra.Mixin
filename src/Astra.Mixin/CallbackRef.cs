using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Astra.Mixin;

/// <summary>A stack-only callback for a void method. Copies share the current handler's flag.</summary>
public readonly ref struct CallbackRef
{
    private readonly ref bool _cancelled;

    // Public because the woven host and the contract are separate assemblies.
    /// <summary>Bind a stack callback to an existing cancellation flag. The weaver supplies this storage.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public CallbackRef(bool cancellable, ref bool cancelled) : this(cancellable, ref cancelled, "", At.Head) { }

    /// <summary>Bind a stack callback to a cancellation flag and an explicit injection point.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public CallbackRef(bool cancellable, ref bool cancelled, string id, At point)
    {
        _id = id;
        Point = point;
        Cancellable = cancellable;
        _cancelled = ref cancelled;
    }

    private readonly string? _id;
    /// <summary>The explicit callback ID or, by default, the name of the target method.</summary>
    public string Id => _id ?? "";
    /// <summary>Where this handler runs in the target method.</summary>
    public At Point { get; }
    /// <summary>Whether the handler may end this invocation early.</summary>
    public bool Cancellable { get; }
    /// <summary>Whether this handler has requested an early return.</summary>
    public bool IsCancelled => Cancellable && _cancelled;

    /// <summary>Stop the current invocation. Throws if the handler does not allow cancellation.</summary>
    public void Cancel()
    {
        if (!Cancellable)
            throw new InvalidOperationException("This handler must declare Cancellable = true to cancel.");
        _cancelled = true;
    }
}

/// <summary>By-value, stack-only access to this handler's cancellation flag and the typed result.</summary>
public readonly ref struct CallbackRef<T>
{
    private readonly CallbackRef _control;
    private readonly ref T _value;
    private readonly bool _cancelOnSet;

    /// <summary>Bind the callback to the flag and result slots for one synchronous invocation.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public CallbackRef(bool cancellable, ref bool cancelled, ref T value, bool atHead)
        : this(cancellable, ref cancelled, ref value, "", atHead ? At.Head : At.Return, atHead) { }

    /// <summary>Bind an identified callback to the current invocation and select its assignment policy.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public CallbackRef(bool cancellable, ref bool cancelled, ref T value, string id, At point, bool cancelOnSet)
    {
        _control = new CallbackRef(cancellable, ref cancelled, id, point);
        _value = ref value;
        _cancelOnSet = point == At.Head || cancelOnSet;
    }

    /// <summary>The explicit callback ID or, by default, the name of the target method.</summary>
    public string Id => _control.Id;
    /// <summary>Where this handler runs in the target method.</summary>
    public At Point => _control.Point;

    /// <summary>Whether the handler may end this invocation early.</summary>
    public bool Cancellable => _control.Cancellable;
    /// <summary>Whether this handler has requested an early return.</summary>
    public bool IsCancelled => _control.IsCancelled;
    /// <summary>Stop the current invocation. Throws if the handler does not allow cancellation.</summary>
    public void Cancel() => _control.Cancel();

    /// <summary>Read or change the result in the current stack frame. Assigning at entry requests cancellation.</summary>
    public T ReturnValue
    {
        get
        {
            EnsureBound();
            return _value;
        }
        set
        {
            if (_cancelOnSet) Cancel();
            EnsureBound();
            _value = value;
        }
    }

    /// <summary>Set the result and stop the callback chain. Requires a cancellable handler.</summary>
    public void CancelWith(T value)
    {
        Cancel();
        _value = value;
    }

    private void EnsureBound()
    {
        if (Unsafe.IsNullRef(ref _value))
            throw new InvalidOperationException("CallbackRef has no active result.");
    }
}
