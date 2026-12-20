using TermFlow.Terminal;

namespace TermFlow.Core;

public interface IWidget
{
    public void Render(ICanvas canvas);
}
