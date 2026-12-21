/* SPDX-License-Identifier: MPL-2.0
 * Copyright (c) 2026 1R1an1 */
using System;
using TermFlow.Core;

namespace TermFlow.Terminal;

/// <summary>
/// Canvas virtual dentro de un <see cref="TermCanvas"/>: un rectángulo con coordenadas propias
/// base 0 que traduce todas sus operaciones al canvas padre. No tiene buffers ni Flush propio,
/// y ninguna operación modifica celdas fuera de su rectángulo.
/// </summary>
public sealed class VirtualCanvas : ICanvas
{
    /// <summary>Canvas padre sobre el que se dibuja todo el contenido.</summary>
    private readonly ICanvas _parent;

    public Rect Area { get; }

    /// <summary>
    /// Inicializa el canvas virtual sobre el rectángulo indicado.
    /// </summary>
    /// <param name="parent">Canvas padre sobre el que se dibuja.</param>
    /// <param name="area">Area del canvas, basado en el padre.</param>
    /// <exception cref="ArgumentOutOfRangeException">Si el rectángulo se sale del canvas padre o es 0.</exception>
    internal VirtualCanvas(ICanvas parent, Rect area)
    {
        ArgumentNullException.ThrowIfNull(parent, nameof(parent));
        ArgumentOutOfRangeException.ThrowIfZero(area.Width, nameof(area.Width));
        ArgumentOutOfRangeException.ThrowIfZero(area.Height, nameof(area.Height));

        // El rectángulo tiene que entrar en el padre
        if (area.Y2 >= parent.Area.Height)
            throw new ArgumentOutOfRangeException(nameof(area.Y2), "El rectángulo se sale del canvas padre.");
        if (area.X2 >= parent.Area.Width)
            throw new ArgumentOutOfRangeException(nameof(area.X2), "El rectángulo se sale del canvas padre.");

        _parent = parent;
        Area = area;
    }

    /// <summary>
    /// Crea un canvas virtual dentro de este, en coordenadas locales.
    /// </summary>
    /// <param name="x1">Columna local base 0 donde empieza.</param>
    /// <param name="y1">Fila local base 0 donde empieza.</param>
    /// <param name="x2">Columna local base 0 donde termina (inclusive).</param>
    /// <param name="y2">Fila local base 0 donde termina (inclusive).</param>
    /// <exception cref="ArgumentOutOfRangeException">Si alguna coordenada es negativa o el
    /// rectángulo se sale de este canvas.</exception>
    /// <returns>El canvas virtual creado.</returns>
    public VirtualCanvas CreateSubCanvas(ushort x1, ushort y1, ushort x2, ushort y2)
    {
        if (x1 > x2) (x1, x2) = (x2, x1);
        if (y1 > y2) (y1, y2) = (y2, y1);

        return new(this, new() { X = x1, Y = y1, Y2 = y2, X2 = x2 });
    }

    /// <summary>
    /// Crea un canvas virtual dentro de este, en coordenadas locales.
    /// </summary>
    /// <param name="area">Area del canvas, basado las cordenadas locales.</param>
    /// <exception cref="ArgumentOutOfRangeException">Si el rectángulo se sale del canvas padre o es 0.</exception>
    /// <returns>El canvas virtual creado.</returns>
    public VirtualCanvas CreateSubCanvas(Rect area)
        => new(this, area);

    /// <summary>
    /// Escribe texto de forma horizontal en una posición del canvas virtual.
    /// Soporta secuencias ANSI dentro del string, aplicando el color a los caracteres subsiguientes.
    /// Los caracteres que caen fuera de los bordes se descartan.
    /// </summary>
    /// <param name="x">Columna base 0 donde empezar a escribir.</param>
    /// <param name="y">Fila base 0 donde escribir.</param>
    /// <param name="text">Texto a escribir (puede contener ANSI).</param>
    /// <param name="color">Color inicial por defecto.</param>
    /// <exception cref="ArgumentNullException">Si <paramref name="text"/> es <c>null</c>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Si <paramref name="y"/> está fuera del rango del canvas virtual o si <paramref name="x"/> es negativo.</exception>
    public void WriteAt(int x, int y, string text, AnsiColor color = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (y < 0 || y >= Area.Height) throw new ArgumentOutOfRangeException(nameof(y), "La fila Y está fuera del sub-canvas.");
        if (x < 0) throw new ArgumentOutOfRangeException(nameof(x), "La columna X no puede ser negativa.");

        _parent.WriteClipped(Area.X + x, Area.Y + y, text, color, false, Area.X + Area.Width - 1);
    }

    /// <summary>
    /// Escribe texto en vertical comenzando desde una posición del canvas virtual.
    /// Soporta secuencias ANSI dentro del string, aplicando el color a los caracteres.
    /// Cada carácter se escribe en una fila consecutiva, manteniendo la misma columna.
    /// Los caracteres que caen fuera de los bordes se descartan.
    /// </summary>
    /// <param name="x">Columna base 0 donde escribir.</param>
    /// <param name="y">Fila base 0 donde comenzar a escribir verticalmente.</param>
    /// <param name="text">Texto a escribir verticalmente (cada carácter en una línea).</param>
    /// <param name="color">Color inicial por defecto.</param>
    /// <exception cref="ArgumentNullException">Si <paramref name="text"/> es <c>null</c>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Si <paramref name="x"/> está fuera del rango del canvas virtual o si <paramref name="y"/> es negativo.</exception>
    public void WriteVertical(int x, int y, string text, AnsiColor color = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (x < 0 || x >= Area.Width) throw new ArgumentOutOfRangeException(nameof(x), "La columna X está fuera del sub-canvas.");
        if (y < 0) throw new ArgumentOutOfRangeException(nameof(y), "La fila Y no puede ser negativa.");

        _parent.WriteClipped(Area.X + x, Area.Y + y, text, color, true, Area.Y + Area.Height - 1);
    }

    void ICanvas.WriteClipped(int x, int y, string text, AnsiColor color, bool isVertical, int clip)
        => _parent.WriteClipped(Area.X + x, Area.Y + y, text, color, isVertical, (isVertical ? Area.Y : Area.X) + clip);

    /// <summary>Limpia todo el sub-canvas.</summary>
    public void Clear()
        => ClearArea(0, 0, Area.Width - 1, Area.Height - 1);

    /// <summary>
    /// Limpia una fila del canvas virtual, únicamente sus columnas (no toda la fila del padre).
    /// </summary>
    /// <param name="y">Fila base 0 a limpiar.</param>
    /// <exception cref="ArgumentOutOfRangeException">Si <paramref name="y"/> está fuera del rango del canvas virtual.</exception>
    public void ClearLine(int y)
    {
        if (y < 0 || y >= Area.Height)
            throw new ArgumentOutOfRangeException(nameof(y), "La fila está fuera del sub-canvas.");
        ClearArea(0, y, Area.Width - 1, y);
    }

    /// <summary>
    /// Limpia un área rectangular del canvas virtual poniendo espacios y color <c>null</c>.
    /// Las coordenadas invertidas se ordenan y el área se recorta a los bordes del canvas virtual.
    /// </summary>
    /// <param name="x1">Columna inicial base 0.</param>
    /// <param name="y1">Fila inicial base 0.</param>
    /// <param name="x2">Columna final base 0.</param>
    /// <param name="y2">Fila final base 0.</param>
    /// <exception cref="ArgumentOutOfRangeException">Si alguna coordenada es negativa.</exception>
    public void ClearArea(int x1, int y1, int x2, int y2)
    {
        if (x1 < 0 || y1 < 0 || x2 < 0 || y2 < 0)
            throw new ArgumentOutOfRangeException("Las coordenadas no pueden ser negativas.");

        // Mismo criterio que el padre: coordenadas invertidas se ordenan
        if (x1 > x2) (x1, x2) = (x2, x1);
        if (y1 > y2) (y1, y2) = (y2, y1);

        // Limitamos al sub-canvas para no borrar fuera de él
        x2 = Math.Min(x2, Area.Width - 1);
        y2 = Math.Min(y2, Area.Height - 1);
        if (x1 > x2 || y1 > y2) return; // El área quedó afuera

        _parent.ClearArea(Area.X + x1, Area.Y + y1, Area.X + x2, Area.Y + y2);
    }

    /// <summary>
    /// Limpia una línea del canvas virtual desde una posición X hasta el final de su línea o un
    /// largo determinado.
    /// </summary>
    /// <param name="x">Columna base 0 desde donde empezar a limpiar.</param>
    /// <param name="y">Fila base 0 a limpiar.</param>
    /// <param name="length">
    /// Cantidad de caracteres a limpiar.
    /// Si es mayor que 0, limpia exactamente esa cantidad de caracteres desde <paramref name="x"/>.
    /// Si es 0, limpia hasta el final de la línea del canvas virtual.
    /// Si es menor que 0, limpia hasta el final de la línea, dejando sin tocar los últimos <c>-length</c> caracteres.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">Si <paramref name="x"/> o <paramref name="y"/> están fuera del canvas virtual.</exception>
    public void ClearLineFrom(int x, int y, int length = 0)
    {
        if (y < 0 || y >= Area.Height)
            throw new ArgumentOutOfRangeException(nameof(y), "La fila está fuera del sub-canvas.");
        if (x < 0 || x >= Area.Width)
            throw new ArgumentOutOfRangeException(nameof(x), "La columna está fuera del sub-canvas.");

        if (length == 0)
            ClearArea(x, y, Area.Width - 1, y);
        else
        {
            int endX = length < 0 ? Area.Width - (-length) - 1 : x + length - 1;
            if (endX >= x) ClearArea(x, y, endX, y);
        }
    }

    /// <summary>
    /// Limpia desde una posición hasta el final del canvas virtual (equivalente por superficie a \x1b[J).
    /// </summary>
    /// <param name="x">Columna base 0.</param>
    /// <param name="y">Fila base 0.</param>
    /// <exception cref="ArgumentOutOfRangeException">Si las coordenadas (x, y) están fuera del canvas virtual.</exception>
    public void ClearFromPoint(int x, int y)
    {
        if (y < 0 || y >= Area.Height || x < 0 || x >= Area.Width)
            throw new ArgumentOutOfRangeException("Las coordenadas (x, y) están fuera del sub-canvas.");
        ClearArea(x, y, Area.Width - 1, Area.Height - 1);
    }

    public void RenderWidget(IWidget widget, Rect area)
    {
        if (area == Area)
            widget.Render(this, Area);
        else
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan(area.X, Area.Width);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(area.Y, Area.Height);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(area.X2, Area.Width);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(area.Y2, Area.Height);

            var c = CreateSubCanvas(area.X, area.Y, area.X2, area.Y2);
            widget.Render(c, c.Area);
        }
    }
}
