using Microsoft.UI.Dispatching;

namespace ControlDeck.App.Helpers;

public sealed class UiDispatcher
{
    private DispatcherQueue? _queue;

    public void Initialize(DispatcherQueue queue)
    {
        _queue = queue;
    }

    public void Enqueue(Action action)
    {
        if (_queue is null || _queue.HasThreadAccess)
        {
            action();
            return;
        }

        _queue.TryEnqueue(() => action());
    }
}
