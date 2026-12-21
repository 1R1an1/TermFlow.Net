using System;

namespace TermFlow.Terminal;

/// <summary>
/// Struct que representa un rectangulo en un espacio
/// </summary>
public record struct Rect
{
    /// <summary>Obtiene la posicion X.</summary>
    public ushort X { get; set; }

    /// <summary>Obtiene la posicion Y.</summary>
    public ushort Y { get; set; }

    /// <summary>Obtiene el ancho desde X.</summary>
    public ushort Width { get; set; }

    /// <summary>Obtiene el alto desde Y.</summary>
    public ushort Height { get; set; }

    internal ushort X2 { readonly get => (ushort)(X + Width - 1); set { ArgumentOutOfRangeException.ThrowIfLessThan(value, X, nameof(value)); Width = (ushort)(value - X + 1); } }
    internal ushort Y2 { readonly get => (ushort)(Y + Height - 1); set { ArgumentOutOfRangeException.ThrowIfLessThan(value, Y, nameof(value)); Height = (ushort)(value - Y + 1); } }
}
