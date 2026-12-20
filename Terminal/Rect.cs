namespace TermFlow.Terminal;

/// <summary>
/// Struct que representa un rectangulo en un espacio
/// </summary>
public struct Rect
{
    /// <summary>Obtiene la posicion X.</summary>
    public int X { get; init; }

    /// <summary>Obtiene la posicion Y.</summary>
    public int Y { get; init; }

    /// <summary>Obtiene el ancho desde X.</summary>
    public int Width { get; init; }

    /// <summary>Obtiene el alto desde Y.</summary>
    public int Height { get; init; }
}
