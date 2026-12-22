/* SPDX-License-Identifier: MPL-2.0
 * Copyright (c) 2026 1R1an1 */
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using TermFlow.Core;
using TermFlow.Dev;
using Wcwidth;

namespace TermFlow.Terminal;

/// <summary>
/// Motor de renderizado intermedio (Canvas Virtual) para consola.
/// Mantiene un mapa de la pantalla en memoria y genera un único string optimizado
/// con secuencias ANSI para un solo <see cref="Console.Write(string)"/>, evitando el parpadeo.
/// Implementa renderizado diferencial (Dirty Tracking), actualizando únicamente
/// las celdas que cambiaron desde el último frame para maximizar el rendimiento.
/// </summary>
public class TermCanvas : ICanvas
{
    private TermRender.Cell[,] _buffer;
    private bool[,] _dirty;
    private bool[,] _touched;
    private readonly List<(int X, int Y)> _touchedCells = [];

    private static readonly Rune SpaceRune = new(' ');
    private static readonly Rune EmptyRune = new('\0');

    private ushort _width;
    private ushort _height;
    private bool _anyDirty = true;
    private bool _clearTerminal = false;
    private int _minDirtyY = int.MaxValue;
    private int _maxDirtyY = int.MinValue;
    internal readonly Lock _syncLock = new();

    /// <summary>
    /// Obtiene o establece donde se posicionará el cursor real (base 0) de la consola en el próximo <see cref="Flush"/>.
    /// </summary>
    public (int X, int Y)? CursorPos { get; set; } = null;

    /// <summary>
    /// Obtiene o establece un valor que indica si el cursor real de la consola debe ser visible.
    /// </summary>
    public bool CursorVisible { get; set; } = false;

    /// <summary>
    /// Obtiene el ancho actual del canvas.
    /// </summary>
    public ushort Width { get { lock (_syncLock) return _width; } }

    /// <summary>
    /// Obtiene el alto actual del canvas.
    /// </summary>
    public ushort Height { get { lock (_syncLock) return _height; } }


    public Rect Area { get { lock (_syncLock) return new() { Height = Height, Width = Width, X = 0, Y = 0 }; } }



    /// <summary>
    /// Inicializa una nueva instancia de <see cref="TermCanvas"/>.
    /// </summary>
    internal TermCanvas() => Init();

    /// <summary>
    /// Redimensiona el canvas interno borrando todo el contenido anterior.
    /// Marca el flag <see cref="_forceClearScreen"/> para que el próximo <see cref="Flush"/> limpie la terminal.
    /// </summary>
    /// <param name="newWidth">Nuevo ancho.</param>
    /// <param name="newHeight">Nuevo alto.</param>
    /// <exception cref="ArgumentOutOfRangeException">Si el ancho o alto son menores o iguales a 0.</exception>
    internal void Resize(ushort newWidth, ushort newHeight)
    {
        lock (_syncLock)
        {
            if (_width == newWidth && _height == newHeight && _buffer != null) return;

            _width = newWidth;
            _height = newHeight;
            _buffer = new TermRender.Cell[newWidth, newHeight];
            _dirty = new bool[newWidth, newHeight];
            _touched = new bool[newWidth, newHeight];
            _touchedCells.Clear();
        }
    }

    /// <summary>
    /// Inicializa los arrays del canvas. Aprovecha la inicialización por defecto de C# ('\0' y null) evitando bucles innecesarios.
    /// </summary>
    /// <param name="inicialWidth">Ancho inicial.</param>
    /// <param name="inicialHeight">Alto inicial.</param>
    private void Init()
    {
        lock (_syncLock)
        {
            int width = Console.WindowWidth, height = Console.WindowHeight;

            _width = (ushort)width;
            _height = (ushort)height;
            _touched = new bool[width, height];
            _buffer = new TermRender.Cell[width, height];
            _dirty = new bool[width, height];
        }
    }

    /// <summary>
    /// Actualiza el valor de una celda individual.
    /// Compara contra el Front Buffer para saber si cambió respecto a la consola real.
    /// Si el carácter es un espacio y la celda ya estaba vacía ('\0' o ' '), no hace nada para evitar ensuciar la celda.
    /// </summary>
    /// <param name="x">Columna base 0.</param>
    /// <param name="y">Fila base 0.</param>
    /// <param name="c">Nuevo carácter.</param>
    /// <param name="colorCode">Nuevo código de color ANSI. Se suele pasar <c>null</c> para limpiar.</param>
    /// <param name="forceDirty">Si no es <c>null</c>, fuerza el estado de suciedad de la celda al valor indicado.</param>
    private void SetCell(int x, int y, Rune c, string colorCode, bool isContinuation = false)
    {
        ref var cell = ref _buffer[x, y];
        if (cell.Char == c && cell.ColorCode == colorCode && cell.IsContinuation == isContinuation)
            return;

        cell.Char = c;
        cell.ColorCode = colorCode;
        cell.IsContinuation = isContinuation;
        _dirty[x, y] = true;
        _anyDirty = true;
        if (y < _minDirtyY) _minDirtyY = y;
        if (y > _maxDirtyY) _maxDirtyY = y;

        if (!_touched[x, y])
        {
            _touched[x, y] = true;
            _touchedCells.Add((x, y));
        }
    }

    /// <summary>
    /// Limpia todo el canvas interno usando <see cref="Array.Clear"/>, reiniciando todo a '\0' y <c>null</c>.
    /// Fuerza un borrado total de la pantalla en el próximo <see cref="Flush"/>.
    /// </summary>
    public void Clear()
    {
        lock (_syncLock)
        {
            Array.Clear(_buffer);
            Array.Clear(_dirty);
            Array.Clear(_touched);

            _anyDirty = false;
            _touchedCells.Clear();
            _clearTerminal = true;
            _minDirtyY = int.MaxValue;
            _maxDirtyY = int.MinValue;
        }
    }

    /// <summary>
    /// Escribe texto en una posición específica con un color determinado.
    /// Soporta secuencias ANSI (ej: \x1b[31m, <see cref="AnsiColor.Red"/>, <see cref="ThemeColors.Primary"/>) dentro del string, aplicando el color
    /// a los caracteres subsiguientes sin romper el posicionamiento del cursor lógico.
    /// </summary>
    /// <param name="x">Columna base 0 donde empezar a escribir.</param>
    /// <param name="y">Fila base 0 donde escribir.</param>
    /// <param name="text">Texto a escribir (puede contener ANSI).</param>
    /// <param name="color">Color inicial por defecto.</param>
    /// <exception cref="ArgumentNullException">Si <paramref name="text"/> es <c>null</c>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Si <paramref name="y"/> está fuera del rango del canvas o si <paramref name="x"/> es negativo.</exception>
    public void WriteAt(int x, int y, string text, AnsiColor color = null)
        => WriteInternal(x, y, text, color, isVertical: false);

    /// <summary>
    /// Escribe texto en vertical comenzando desde una posición específica.
    /// Soporta secuencias ANSI (ej: \x1b[31m, <see cref="AnsiColor.Red"/>, <see cref="ThemeColors.Primary"/>) dentro del string, aplicando el color a los caracteres.
    /// Cada carácter se escribe en una fila consecutiva, manteniendo la misma columna.
    /// </summary>
    /// <param name="x">Columna base 0 donde empezar a escribir.</param>
    /// <param name="y">Fila base 0 donde comenzar a escribir verticalmente.</param>
    /// <param name="text">Texto a escribir verticalmente (cada carácter en una línea).</param>
    /// <param name="color">Color inicial por defecto.</param>
    /// <exception cref="ArgumentNullException">Si <paramref name="text"/> es <c>null</c>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Si <paramref name="x"/> está fuera del rango del canvas o si <paramref name="y"/> es negativo.</exception>
    public void WriteVertical(int x, int y, string text, AnsiColor color = null)
        => WriteInternal(x, y, text, color, isVertical: true);

    /// <summary>
    /// Lógica interna compartida para escribir texto horizontal o vertical.
    /// La coordenada fija no puede salirse del canvas y la que avanza no puede ser negativa
    /// y se recorta en <paramref name="clip"/>.
    /// </summary>
    /// <param name="x">Columna base 0 donde empezar a escribir.</param>
    /// <param name="y">Fila base 0 donde empezar a escribir.</param>
    /// <param name="text">Texto a escribir (puede contener ANSI).</param>
    /// <param name="color">Color inicial por defecto.</param>
    /// <param name="isVertical"><c>true</c> escribe en vertical, <c>false</c> en horizontal.</param>
    /// <param name="clip">Última celda (inclusive) en el eje que avanza: X si es horizontal, Y si es vertical. <c>int.MaxValue</c> = sin recorte.</param>
    /// <exception cref="ArgumentNullException">Si <paramref name="text"/> es <c>null</c>.</exception>
    private void WriteInternal(int x, int y, string text, AnsiColor color, bool isVertical, int clip = int.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(text);

        // La coordenada FIJA se valida por rango; la que AVANZA no puede ser negativa
        if (isVertical)
        {
            if (x < 0 || x >= _width) throw new ArgumentOutOfRangeException(nameof(x), "La columna X está fuera del canvas.");
            if (y < 0) throw new ArgumentOutOfRangeException(nameof(y), "La fila Y no puede ser negativa.");
        }
        else
        {
            if (y < 0 || y >= _height) throw new ArgumentOutOfRangeException(nameof(y), "La fila Y está fuera del canvas.");
            if (x < 0) throw new ArgumentOutOfRangeException(nameof(x), "La columna X no puede ser negativa.");
        }

        string currentColorCode = color ?? ThemeColors.Reset;
        int currentX = x;
        int currentY = y;

        foreach (var (segment, isAnsi) in text.ParseAnsi())
        {
            if (isAnsi)
            {
                if (segment == "\x1b[0m" || segment == "\x1b[m")
                    currentColorCode = ThemeColors.Reset;
                else
                    currentColorCode = currentColorCode == ThemeColors.Reset ? segment : currentColorCode + segment;
            }
            else
            {
                lock (_syncLock)
                {
                    foreach (Rune r in segment.EnumerateRunes())
                    {
                        int w = UnicodeCalculator.GetWidth(r);
                        if (w <= 0) continue;

                        if (isVertical)
                        {
                            if (currentY < _height && currentY <= clip)
                                SetCell(currentX, currentY, r, currentColorCode);
                            currentY++;
                        }
                        else
                        {
                            if (currentX < _width && currentX <= clip)
                            {
                                SetCell(currentX, currentY, r, currentColorCode);
                                if (w == 2 && currentX + 1 < _width && currentX + 1 <= clip)
                                    SetCell(currentX + 1, currentY, SpaceRune, currentColorCode, isContinuation: true);
                            }
                            currentX += w;
                        }
                    }
                }
            }
        }
    }

    /// <summary>
    /// Igual que <see cref="WriteAt"/>/<see cref="WriteVertical"/>, pero con la escritura recortada
    /// en <paramref name="clip"/> (celda inclusive) sobre el eje que avanza, en coordenadas absolutas.
    /// Lo usa <see cref="VirtualCanvas"/> para escribir dentro de su área.
    /// </summary>
    void ICanvas.WriteClipped(int x, int y, string text, AnsiColor color, bool isVertical, int clip)
    {
        // La coordenada fija afuera del canvas = el padre se achicó y el sub quedó
        // afuera: no-op silencioso en vez de excepción a mitad del render
        if (isVertical) { if (x < 0 || x >= _width) return; }
        else if (y < 0 || y >= _height) return;

        WriteInternal(x, y, text, color, isVertical, clip);
    }

    /// <summary>Limpia una celda y, si corresponde, su vecina wide para no dejar mitades huérfanas.</summary>
    private void ClearCellWideAware(int x, int y)
    {
        if (x + 1 < _width && _buffer[x + 1, y].IsContinuation)
            SetCell(x + 1, y, SpaceRune, null);
        if (x > 0 && _buffer[x, y].IsContinuation)
            SetCell(x - 1, y, SpaceRune, null);
        SetCell(x, y, SpaceRune, null);
    }

    /// <summary>
    /// Limpia una fila completa en el canvas poniendo espacios y color <c>null</c>.
    /// </summary>
    /// <param name="y">Fila base 0 a limpiar.</param>
    /// <exception cref="ArgumentOutOfRangeException">Si <paramref name="y"/> está fuera del rango del canvas.</exception>
    public void ClearLine(ushort y)
    {
        lock (_syncLock)
        {
            if (y < 0 || y >= _height) throw new ArgumentOutOfRangeException(nameof(y), "La fila está fuera del canvas.");

            for (int x = 0; x < _width; x++)
                SetCell(x, y, SpaceRune, null);
        }
    }

    internal void Flush(TermRender render)
    {
        lock (_syncLock)
        {
            if (!_anyDirty && !_clearTerminal) return;

            ushort w = (ushort)Console.WindowWidth, h = (ushort)Console.WindowHeight;
            render.Render(_buffer, _dirty, _minDirtyY, _maxDirtyY, _clearTerminal);
            render.Resize(w, h);
            Resize(w, h);

            _anyDirty = false;
            _clearTerminal = false;
            _minDirtyY = 0;
            _maxDirtyY = 0;
            foreach (var (tx, ty) in _touchedCells)
            {
                ref var cell = ref _buffer[tx, ty];
                if ((cell.Char != EmptyRune && cell.Char != SpaceRune) || (cell.ColorCode != null && cell.ColorCode != ThemeColors.Reset))
                {
                    cell.Char = SpaceRune;
                    cell.ColorCode = null;
                    cell.IsContinuation = false;
                    _dirty[tx, ty] = true;
                    _anyDirty = true;
                    if (ty < _minDirtyY) _minDirtyY = ty;
                    if (ty > _maxDirtyY) _maxDirtyY = ty;
                }
                _touched[tx, ty] = false;
            }
            _touchedCells.Clear();
        }
    }

    /// <summary>
    /// Limpia un área rectangular desde (x1, y1) hasta (x2, y2) poniendo espacios y color <c>null</c>.
    /// Solo marca como sucias las celdas que pasan de tener texto a estar vacías.
    /// </summary>
    /// <param name="x1">Columna inicial base 0.</param>
    /// <param name="y1">Fila inicial base 0.</param>
    /// <param name="x2">Columna final base 0.</param>
    /// <param name="y2">Fila final base 0.</param>
    /// <exception cref="ArgumentOutOfRangeException">Si alguna coordenada es negativa.</exception>
    public void ClearArea(Rect area)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(area.X, Width);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(area.Y, Height);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(area.X2, Width);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(area.Y2, Height);

        lock (_syncLock)
        {
            for (int y = area.Y; y <= area.Y2; y++)
                for (int x = area.X; x <= area.X2; x++)
                    ClearCellWideAware(x, y);
        }
    }

    /// <summary>
    /// Limpia una línea desde una posición X hasta un largo determinado o el final de la consola (equivalente a \x1b[K).
    /// </summary>
    /// <param name="x">Columna base 0 desde donde empezar a limpiar.</param>
    /// <param name="y">Fila base 0 a limpiar.</param>
    /// <param name="length">
    /// Cantidad de caracteres a limpiar.
    /// Si es mayor que 0, limpia exactamente esa cantidad de caracteres desde <paramref name="x"/>.
    /// Si es 0, limpia desde <paramref name="x"/> hasta el final de la línea.
    /// Si es menor que 0, limpia desde <paramref name="x"/> hasta el final de la línea,
    /// dejando sin tocar los últimos <c>-length</c> caracteres.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">Si <paramref name="x"/> o <paramref name="y"/> están fuera del canvas.</exception>
    public void ClearLineFrom(ushort x, ushort y, ushort length = 0)
    {
        lock (_syncLock)
        {
            if (y < 0 || y >= _height) throw new ArgumentOutOfRangeException(nameof(y), "La fila está fuera del canvas.");
            if (x < 0 || x >= _width) throw new ArgumentOutOfRangeException(nameof(x), "La columna está fuera del canvas.");

            if (length == 0)
            {
                for (int i = x; i < _width; i++)
                    ClearCellWideAware(i, y);
            }
            else
            {
                int endX = length < 0 ? _width - -length - 1 : x + length - 1;
                if (endX >= x) ClearArea(new() { X = x, Y = y, X2 = (ushort)endX, Y2 = y });
            }
        }
    }

    /// <summary>
    /// Limpia desde una posición (x, y) hasta el final de la consola (equivalente a \x1b[J).
    /// Programa el comando ANSI para ejecutarse en el próximo Flush.
    /// </summary>
    /// <param name="x">Columna base 0.</param>
    /// <param name="y">Fila base 0.</param>
    /// <exception cref="ArgumentOutOfRangeException">Si las coordenadas están fuera del canvas.</exception>
    public void ClearFromPoint(ushort x, ushort y)
    {
        if (y < 0 || y >= _height || x < 0 || x >= _width)
            throw new ArgumentOutOfRangeException("Las coordenadas (x, y) están fuera del canvas.");

        lock (_syncLock)
        {
            int startX = _buffer[x, y].IsContinuation ? x - 1 : x;

            for (int j = y; j < _height; j++)
                for (int i = (j == y) ? startX : 0; i < _width; i++)
                    ClearCellWideAware(i, j);
        }
    }

    public void RenderWidget(IWidget widget, Rect area)
    {
        if (area == Area)
            widget.Render(this, Area);
        else
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan(area.X, Width);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(area.Y, Height);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(area.X2, Width);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(area.Y2, Height);

            var c = CreateSubCanvas(area.X, area.Y, (ushort)(area.X + area.Width - 1), (ushort)(area.Y + area.Height - 1));
            widget.Render(c, c.Area);
        }
    }


    /// <summary>
    /// Crea un <see cref="VirtualCanvas"/> dentro de este canvas, desde (x1, y1) hasta (x2, y2),
    /// ambos inclusivos.
    /// </summary>
    /// <param name="x1">Columna base 0 donde empieza.</param>
    /// <param name="y1">Fila base 0 donde empieza.</param>
    /// <param name="x2">Columna base 0 donde termina (inclusive).</param>
    /// <param name="y2">Fila base 0 donde termina (inclusive).</param>
    /// <exception cref="ArgumentOutOfRangeException">Si el rectángulo se sale del canvas padre o es 0.</exception>
    /// <returns>El canvas virtual creado.</returns>
    public VirtualCanvas CreateSubCanvas(ushort x1, ushort y1, ushort x2, ushort y2)
    {
        if (x1 > x2) (x1, x2) = (x2, x1);
        if (y1 > y2) (y1, y2) = (y2, y1);

        return new(this, new() { X = x1, Y = y1, Y2 = y2, X2 = x2 });
    }

    /// <summary>
    /// Crea un <see cref="VirtualCanvas"/> dentro de este canvas, desde (area.X, area.Y) con tamaño (area.Width, area.Height).
    /// </summary>
    /// <param name="area">Area del nuevo canvas virtual.</param>
    /// <exception cref="ArgumentOutOfRangeException">Si el rectángulo se sale del canvas padre o es 0.</exception>
    /// <returns>El canvas virtual creado.</returns>
    public VirtualCanvas CreateSubCanvas(Rect area)
        => new(this, area);
}
