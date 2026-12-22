using System;
using System.Threading;
using System.Threading.Tasks;
using TermFlow.Core;

namespace TermFlow.Terminal;

public class DefaultTerminal
{
    private readonly TermCanvas _term = new();
    private readonly TermRender _render = new();
    private bool isDrawing = false;

    internal DefaultTerminal() => Engine.AlternateBuffer(true);

    // ---------------- SYNC ---------------- //
    private Action<TermCanvas> _drawAction;
    public void Draw(Action<TermCanvas> drawAction)
    {
        if (Interlocked.Exchange(ref isDrawing, true))
            throw new InvalidOperationException("No puedes llamar a Draw/DrawAsync mientras ya hay uno en ejecucion");

        var isErr = false;
        try { drawAction(_term); }
        catch { isErr = true; }

        if (isErr)
            _term.Clear();

        _term.Flush(_render);
        Interlocked.Exchange(ref isDrawing, false);
    }

    public void Draw()
    {
        if (_drawAction == null)
            throw new InvalidOperationException("No puedes llamar a Draw sin antes setear la accion con SetDrawAction o usar Draw(drawAction)");

        Draw(_drawAction);
    }
    public void SetDrawAction(Action<TermCanvas> drawAction) => _drawAction = drawAction;


    // ---------------- ASYNC ---------------- //
    private Func<TermCanvas, Task> _drawAsyncFunc;
    public async Task DrawAsync(Func<TermCanvas, Task> drawAsyncFunc)
    {
        if (Interlocked.Exchange(ref isDrawing, true))
            throw new InvalidOperationException("No puedes llamar a Draw/DrawAsync mientras ya hay uno en ejecucion");

        var isErr = false;
        try { await drawAsyncFunc(_term); }
        catch { isErr = true; }

        if (isErr)
            _term.Clear();

        _term.Flush(_render);
        Interlocked.Exchange(ref isDrawing, false);
    }

    public async Task DrawAsync()
    {
        if (_drawAsyncFunc == null)
            throw new InvalidOperationException("No puedes llamar a DrawAsync sin antes setear el func con SetDrawAsyncFunc o usar DrawAsync(drawAsyncFunc)");

        await DrawAsync(_drawAsyncFunc);
    }
    public void SetDrawAsyncFunc(Func<TermCanvas, Task> drawAsyncFunc) => _drawAsyncFunc = drawAsyncFunc;


    internal void Dispose()
    {
        _drawAction = null;
        _drawAsyncFunc = null;
        Engine.AlternateBuffer(false);
    }
}
