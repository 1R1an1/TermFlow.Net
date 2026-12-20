namespace TermFlow.Terminal;

/// <summary>
/// Struct que representa un rectangulo en un espacio
/// </summary>
public struct Rect
{
    /// <summary>Obtiene la posicion X.</summary>
    public ushort X { get; init; }

    /// <summary>Obtiene la posicion Y.</summary>
    public ushort Y { get; init; }

    /// <summary>Obtiene el ancho desde X.</summary>
    public ushort Width { get; init; }

    /// <summary>Obtiene el alto desde Y.</summary>
    public ushort Height { get; init; }
}
