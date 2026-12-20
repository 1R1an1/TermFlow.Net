using System;
using TermFlow.Core;

namespace TermFlow.Terminal;

public class DefaultTerminal
{
    private readonly TermCanvas _term = new();
    private Action<TermCanvas> _drawAction;


    internal DefaultTerminal() => Engine.AlternateBuffer(true);

    public void Draw(Action<TermCanvas> drawAction)
    {
        drawAction(_term);
        _term.Flush();
    }

    public void Draw()
    {
        if (_drawAction == null)
            throw new InvalidOperationException("No puedes llamar a draw sin antes setear la accion con SetDrawAction o usar Draw(drawAction)");

        Draw(_drawAction);
    }

    public void SetDrawAction(Action<TermCanvas> drawAction) => _drawAction = drawAction;

    internal void Dispose()
    {
        _drawAction = null;
        Engine.AlternateBuffer(false);
    }
}
