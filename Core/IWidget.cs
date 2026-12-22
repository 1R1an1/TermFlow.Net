using TermFlow.Terminal;

namespace TermFlow.Core;

public interface IWidget
{
    void Render(ICanvas canvas, Rect area);
}
