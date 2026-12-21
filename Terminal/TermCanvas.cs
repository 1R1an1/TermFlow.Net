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
    /// <summary>
    /// Representa una celda individual del canvas virtual en memoria.
    /// Almacena el carácter visible y su código de color ANSI asociado.
    /// </summary>
    private struct Cell
    {
        /// <summary>
        /// El carácter visible a dibujar en la celda.
        /// </summary>
        public Rune Char;

        /// <summary>
        /// El código ANSI (color/estilo) aplicado al carácter.
        /// Se almacena como <see cref="string"/> para facilitar la acumulación de múltiples secuencias ANSI
        /// (ej: color de frente + negrita) sin instanciar objetos complejos.
        /// </summary>
        public string ColorCode;

        /// <summary>
        /// Indica si esta celda es la segunda mitad de un carácter wide (CJK, fullwidth, etc.).
        /// </summary>
        public bool IsContinuation;
    }

    private Cell[,] _buffer;       // Back  Buffer: lo que queremos dibujar
    private Cell[,] _frontBuffer;  // Front Buffer: lo que la terminal realmente tiene ahora
    private bool[,] _dirty;
    private bool[,] _touched;
    private readonly List<(int X, int Y)> _touchedCells = [];

    private static readonly Rune SpaceRune = new(' ');
    private static readonly Rune EmptyRune = new('\0');

    private ushort _width;
    private ushort _height;
    private bool _anyDirty = true;
    private bool _forceClearScreen = false;
    private (int X, int Y)? _pendingClearScreen = null; // Guarda la Y para el \x1b[J
    private readonly Dictionary<int, int> _pendingClearLineX = []; // Y -> X para el \x1b[K
    private string _cursorColor = ThemeColors.Reset;
    private bool? _lastCursorVisible = null;
    private (int X, int Y)? _lastCursorPos;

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


    private int _minDirtyY = int.MaxValue;
    private int _maxDirtyY = int.MinValue;

    private readonly Lock _syncLock = new();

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
    private void Resize(ushort newWidth, ushort newHeight)
    {
        lock (_syncLock)
        {
            if (_width == newWidth && _height == newHeight && _buffer != null) return;

            _width = newWidth;
            _height = newHeight;
            _frontBuffer = new Cell[newWidth, newHeight];
            _buffer = new Cell[newWidth, newHeight];
            _dirty = new bool[newWidth, newHeight];
            _touched = new bool[newWidth, newHeight];
            _touchedCells.Clear();
            _forceClearScreen = true;
            _anyDirty = false;
            _minDirtyY = int.MaxValue;
            _maxDirtyY = int.MinValue;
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
            _frontBuffer = new Cell[width, height];
            _buffer = new Cell[width, height];
            _dirty = new bool[width, height];
            _forceClearScreen = true;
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
    private void SetCell(int x, int y, Rune c, string colorCode, bool isContinuation = false, bool? forceDirty = null)
    {
        Cell front = _frontBuffer[x, y];

        _touched[x, y] = true;
        _touchedCells.Add((x, y));

        if ((c == SpaceRune ? front.Char != SpaceRune && front.Char != EmptyRune : front.Char != c) || front.ColorCode != colorCode || front.IsContinuation != isContinuation)
        {
            ModifyCell(x, y, c, colorCode, isContinuation, dirty: forceDirty ?? true);
            _anyDirty = true;

            if (y < _minDirtyY) _minDirtyY = y;
            if (y > _maxDirtyY) _maxDirtyY = y;
        }
        else if (_buffer[x, y] is var cell && (c == SpaceRune ? cell.Char != SpaceRune && cell.Char != EmptyRune : cell.Char != c) || cell.ColorCode != colorCode || cell.IsContinuation != isContinuation)
            ModifyCell(x, y, c, colorCode, isContinuation, dirty: false);
    }
    /// <summary>Modifica la celda posicionada en <paramref name="x"/>, <paramref name="y"/> con los parametros introducidos</summary>
    private void ModifyCell(int x, int y, Rune c, string colorCode, bool isContinuation, bool dirty)
    {
        _buffer[x, y].Char = c;
        _buffer[x, y].ColorCode = colorCode;
        _buffer[x, y].IsContinuation = isContinuation;
        _dirty[x, y] = dirty;
    }

    /// <summary>Modifica la celda fisica posicionada en <paramref name="x"/>, <paramref name="y"/> con los parametros introducidos</summary>
    private bool SetFront(int x, int y, Rune c, string colorCode, bool isContinuation = false)
    {
        bool changed = _frontBuffer[x, y].Char != c || _frontBuffer[x, y].IsContinuation != isContinuation;
        _frontBuffer[x, y].Char = c;
        _frontBuffer[x, y].ColorCode = colorCode;
        _frontBuffer[x, y].IsContinuation = isContinuation;
        return changed;
    }

    /// <summary>Modifica la celda virtual y la celda fisica posicionada en <paramref name="x"/>, <paramref name="y"/> con los parametros introducidos</summary>
    private bool SetAll(int x, int y, Rune c, string colorCode, bool isContinuation = false, bool? forceDirty = null)
    {
        SetCell(x, y, c, colorCode, isContinuation, forceDirty);
        return SetFront(x, y, c, colorCode, isContinuation);
    }

    /// <summary>
    /// Limpia todo el canvas interno usando <see cref="Array.Clear"/>, reiniciando todo a '\0' y <c>null</c>.
    /// Fuerza un borrado total de la pantalla en el próximo <see cref="Flush"/>.
    /// </summary>
    public void Clear()
    {
        lock (_syncLock)
        {
            Array.Clear(_frontBuffer);
            Array.Clear(_buffer);
            Array.Clear(_dirty);
            Array.Clear(_touched);

            _anyDirty = false;
            _touchedCells.Clear();
            _forceClearScreen = true;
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
                                    SetCell(currentX + 1, currentY, EmptyRune, currentColorCode, isContinuation: true);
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
    private void ClearCellWideAware(int x, int y, bool? forceDirty = null)
    {
        if (x + 1 < _width && _buffer[x + 1, y].IsContinuation)
            SetCell(x + 1, y, SpaceRune, null, forceDirty: forceDirty);
        if (x > 0 && _buffer[x, y].IsContinuation)
            SetCell(x - 1, y, SpaceRune, null, forceDirty: forceDirty);
        SetCell(x, y, SpaceRune, null, forceDirty: forceDirty);
    }

    /// <summary>
    /// Limpia una fila completa en el canvas poniendo espacios y color <c>null</c>.
    /// </summary>
    /// <param name="y">Fila base 0 a limpiar.</param>
    /// <exception cref="ArgumentOutOfRangeException">Si <paramref name="y"/> está fuera del rango del canvas.</exception>
    public void ClearLine(int y)
    {
        if (y < 0 || y >= _height) throw new ArgumentOutOfRangeException(nameof(y), "La fila está fuera del canvas.");

        lock (_syncLock)
        {
            // Actualizamos el buffer interno para que se sepa que está vacío
            bool changed = false;
            for (int x = 0; x < _width; x++)
                changed |= SetAll(x, y, EmptyRune, null, forceDirty: false);

            if (changed)
                _pendingClearLineX[y] = 0;
        }
    }

    /// <summary>
    /// Renderiza en la consola real. Recorre la matriz y SÓLO mueve el cursor
    /// y escribe donde haya bloques de caracteres que cambiaron (Dirty).
    /// Si <see cref="_forceClearScreen"/> está activo, manda un ANSI Clear limpiando la consola entera antes de renderizar.
    /// </summary>
    internal void Flush()
    {
        string output;

        lock (_syncLock)
        {
            if (!_anyDirty && !_forceClearScreen && _lastCursorVisible == CursorVisible && CursorPos == _lastCursorPos) return;

            var sb = new StringBuilder(4096);

            if (_forceClearScreen)
            {
                sb.Append(ThemeColors.Reset);
                _cursorColor = ThemeColors.Reset;
                sb.Append("\x1b[2J");
                _forceClearScreen = false;
            }

            int? cursorX = null;
            int? cursorY = null;

            if (_anyDirty)
            {
                int startY, endY;

                startY = Math.Max(0, _minDirtyY);
                if (_pendingClearScreen.HasValue && _pendingClearScreen.Value.Y < startY)
                    startY = _pendingClearScreen.Value.Y;
                endY = Math.Min(_height - 1, _maxDirtyY);

                for (int y = startY; y <= endY; y++)
                {
                    // --- INYECCIÓN DEL COMANDO \x1b[J ---
                    if (_pendingClearScreen.HasValue && _pendingClearScreen.Value.Y == y)
                    {
                        sb.Append(ThemeColors.Reset);
                        _cursorColor = ThemeColors.Reset;
                        sb.Append($"\x1b[{y + 1};{_pendingClearScreen.Value.X + 1}H\x1b[J");
                        _pendingClearScreen = null;
                    }
                    // --- INYECCIÓN DEL COMANDO \x1b[K (Si lo hubiera para esta línea) ---
                    if (_pendingClearLineX.TryGetValue(y, out int clearX))
                    {
                        sb.Append(ThemeColors.Reset);
                        _cursorColor = ThemeColors.Reset;

                        sb.Append($"\x1b[{y + 1};{clearX + 1}H\x1b[K");
                        _pendingClearLineX.Remove(y);
                    }

                    // Redibujar las celdas dirty de la fila.
                    for (int x = 0; x < _width; x++)
                    {
                        if (_dirty[x, y])
                        {
                            if (_buffer[x, y].IsContinuation)
                            {
                                SetFront(x, y, _buffer[x, y].Char, _buffer[x, y].ColorCode, isContinuation: true);
                                _dirty[x, y] = false;
                                continue;
                            }

                            string cellColor = _buffer[x, y].ColorCode;
                            if (string.IsNullOrEmpty(cellColor)) cellColor = ThemeColors.Reset;

                            if (cursorX != x || cursorY != y)
                            {
                                sb.Append($"\x1b[{y + 1};{x + 1}H");
                                cursorX = x;
                                cursorY = y;
                            }
                            if (cellColor != _cursorColor)
                            {
                                sb.Append(ThemeColors.Reset + (cellColor == ThemeColors.Reset ? "" : cellColor));
                                _cursorColor = cellColor;
                            }

                            bool isWide = x + 1 < _width && _buffer[x + 1, y].IsContinuation;
                            sb.Append(_buffer[x, y].Char.ToString());
                            SetFront(x, y, _buffer[x, y].Char, _buffer[x, y].ColorCode, isContinuation: false);

                            if (isWide)
                            {
                                SetFront(x + 1, y, _buffer[x + 1, y].Char, _buffer[x + 1, y].ColorCode, isContinuation: true);
                                _dirty[x + 1, y] = false;
                                cursorX += 2;
                            }
                            else
                                cursorX++;

                            _dirty[x, y] = false;
                        }
                        else
                            cursorX = null;
                    }
                }
                _pendingClearLineX.Clear();
                _anyDirty = false;
                _minDirtyY = int.MaxValue;
                _maxDirtyY = int.MinValue;
            }

            // --- Lógica de Cursor Real ---
            if (CursorVisible && CursorPos.HasValue && (cursorX != CursorPos.Value.X || cursorY != CursorPos.Value.Y))
                sb.Append($"\x1b[{CursorPos.Value.Y + 1};{CursorPos.Value.X + 1}H");

            _lastCursorPos = CursorPos;

            if (_lastCursorVisible != CursorVisible)
                sb.Append(CursorVisible ? "\x1b[?25h" : "\x1b[?25l");

            _lastCursorVisible = CursorVisible;
            output = sb.Length > 0 ? sb.ToString() : null;

            Resize((ushort)Console.WindowWidth, (ushort)Console.WindowHeight);
        }
        if (output != null)
            Console.Write(output);

        foreach (var (tx, ty) in _touchedCells)
        {
            ref var cell = ref _buffer[tx, ty];
            if ((cell.Char != EmptyRune && cell.Char != SpaceRune) || cell.ColorCode != null)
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

    /// <summary>
    /// Limpia un área rectangular desde (x1, y1) hasta (x2, y2) poniendo espacios y color <c>null</c>.
    /// Solo marca como sucias las celdas que pasan de tener texto a estar vacías.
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

        lock (_syncLock)
        {
            // Ordenamos las coordenadas por si vienen invertidas
            if (x1 > x2) (x1, x2) = (x2, x1);
            if (y1 > y2) (y1, y2) = (y2, y1);

            // Limitamos al tamaño del canvas (clamping)
            x1 = Math.Max(0, x1);
            y1 = Math.Max(0, y1);
            x2 = Math.Min(_width - 1, x2);
            y2 = Math.Min(_height - 1, y2);

            // Si las coordenadas quedaron fuera de rango, no hay nada que limpiar
            if (x1 > x2 || y1 > y2) return;

            // OPTIMIZACIÓN: Si el área cubre todo el ancho de la consola, usamos \x1b[K
            if (x2 == _width - 1)
            {
                for (int y = y1; y <= y2; y++)
                {
                    bool changed = false;
                    for (int x = x1; x < _width; x++)
                        changed |= SetAll(x, y, EmptyRune, null, forceDirty: false);

                    if (changed)
                        _pendingClearLineX[y] = x1;
                }
            }
            else
                for (int y = y1; y <= y2; y++)
                    for (int x = x1; x <= x2; x++)
                        ClearCellWideAware(x, y, null);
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
    public void ClearLineFrom(int x, int y, int length = 0)
    {
        if (y < 0 || y >= _height) throw new ArgumentOutOfRangeException(nameof(y), "La fila está fuera del canvas.");
        if (x < 0 || x >= _width) throw new ArgumentOutOfRangeException(nameof(x), "La columna está fuera del canvas.");

        lock (_syncLock)
        {
            if (length == 0)
            {
                int startX = x;
                if (_buffer[x, y].IsContinuation)
                    startX = x - 1;

                bool changed = false;
                for (int i = startX; i < _width; i++)
                    changed |= SetAll(i, y, EmptyRune, null, forceDirty: false);

                if (changed)
                    _pendingClearLineX[y] = startX;
            }
            else
            {
                int endX = length < 0 ? _width - -length - 1 : x + length - 1;
                if (endX >= x) ClearArea(x, y, endX, y);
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
    public void ClearFromPoint(int x, int y)
    {
        if (y < 0 || y >= _height || x < 0 || x >= _width)
            throw new ArgumentOutOfRangeException("Las coordenadas (x, y) están fuera del canvas.");

        lock (_syncLock)
        {
            int startX = _buffer[x, y].IsContinuation ? x - 1 : x;

            bool changed = false;
            for (int j = y; j < _height; j++)
                for (int i = (j == y) ? startX : 0; i < _width; i++)
                    changed |= SetAll(i, j, EmptyRune, null, forceDirty: false);

            if (changed)
                _pendingClearScreen = (startX, y);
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
