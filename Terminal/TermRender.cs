/* SPDX-License-Identifier: MPL-2.0
 * Copyright (c) 2026 1R1an1 */
using System;
using System.Text;
using TermFlow.Core;

namespace TermFlow.Terminal;

/// <summary>
/// Motor de renderizado intermedio (Canvas Virtual) para consola.
/// Mantiene un mapa de la pantalla en memoria y genera un único string optimizado
/// con secuencias ANSI para un solo <see cref="Console.Write(string)"/>, evitando el parpadeo.
/// Implementa renderizado diferencial (Dirty Tracking), actualizando únicamente
/// las celdas que cambiaron desde el último frame para maximizar el rendimiento.
/// </summary>
internal class TermRender
{
    /// <summary>
    /// Representa una celda individual del canvas virtual en memoria.
    /// Almacena el carácter visible y su código de color ANSI asociado.
    /// </summary>
    internal struct Cell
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


    private Cell[,] _front;
    private string _cursorColor = null;
    private static readonly Rune SpaceRune = new(' ');
    private static readonly Rune EmptyRune = new('\0');
    private bool _terminalSizeChanged = false;
    private int _width;
    private int _height;

    internal TermRender() { Resize((ushort)Console.WindowWidth, (ushort)Console.WindowHeight); }

    private const int TailClearThreshold = 8; // mínimo de celdas en la cola para que \x1b[K compense

    internal void Render(Cell[,] buffer, bool[,] dirty, int minDirtyY, int maxDirtyY, bool clearTerminal)
    {
        var sb = new StringBuilder(4096);

        int? cursorX = null;
        int? cursorY = null;

        if (_terminalSizeChanged || clearTerminal)
        {
            sb.Append(ThemeColors.Reset);
            _cursorColor = ThemeColors.Reset;
            sb.Append("\x1b[2J");
            if (clearTerminal)
                Array.Clear(_front);
            if (_terminalSizeChanged)
                _terminalSizeChanged = false;
        }

        int startY = Math.Max(0, minDirtyY);
        int endY = Math.Min(_height - 1, maxDirtyY);

        for (int y = startY; y <= endY; y++)
        {
            // 3a. Último carácter con contenido (wide-aware: incluye continuation)
            int lastContentX = -1;
            for (int x = _width - 1; x >= 0; x--)
            {
                var c = buffer[x, y];
                if ((c.Char != EmptyRune && c.Char != SpaceRune) || (c.ColorCode != null && c.ColorCode != ThemeColors.Reset) || c.IsContinuation)
                {
                    lastContentX = x;
                    break;
                }
            }

            int tailStartX = lastContentX + 1;
            // Defensivo: no partir un wide char
            if (tailStartX < _width && buffer[tailStartX, y].IsContinuation)
                tailStartX++;

            // 3b. ¿La cola necesita limpiarse? (celdas dirty que difieren del front)
            bool needsTailClear = false;
            for (int x = tailStartX; x < _width; x++)
            {
                if (!dirty[x, y]) continue;
                var bc = buffer[x, y];
                var fc = _front[x, y];
                if (bc.Char != fc.Char || bc.ColorCode != fc.ColorCode
                    || bc.IsContinuation != fc.IsContinuation)
                {
                    needsTailClear = true;
                    break;
                }
            }

            bool useTailClear = needsTailClear && (_width - tailStartX) >= TailClearThreshold;

            // 3c. Recorrer la línea
            for (int x = 0; x < _width; x++)
            {
                // Cola larga → un solo \x1b[K y terminar la línea
                if (useTailClear && x == tailStartX)
                {
                    if (cursorX != x || cursorY != y)
                        sb.Append($"\x1b[{y + 1};{x + 1}H");
                    if (_cursorColor != ThemeColors.Reset)
                    {
                        sb.Append(ThemeColors.Reset);
                        _cursorColor = ThemeColors.Reset;
                    }
                    sb.Append("\x1b[K");

                    for (int tx = tailStartX; tx < _width; tx++)
                    {
                        _front[tx, y] = new Cell { Char = EmptyRune };
                        dirty[tx, y] = false;
                    }
                    cursorX = x;
                    cursorY = y;
                    break;
                }

                if (!dirty[x, y])
                {
                    cursorX = null;
                    continue;
                }

                // Continuación de wide: ya la manejó la cabeza
                if (buffer[x, y].IsContinuation)
                {
                    _front[x, y] = buffer[x, y];
                    dirty[x, y] = false;
                    continue; // cursorX queda donde la cabeza lo dejó
                }

                var bufCell = buffer[x, y];
                var frontCell = _front[x, y];

                // Si coincide con el front, no hay nada que enviar
                if (bufCell.Char == frontCell.Char
                    && bufCell.ColorCode == frontCell.ColorCode
                    && bufCell.IsContinuation == frontCell.IsContinuation)
                {
                    dirty[x, y] = false;
                    cursorX = null;
                    continue;
                }

                string cellColor = bufCell.ColorCode;
                if (string.IsNullOrEmpty(cellColor)) cellColor = ThemeColors.Reset;

                if (cursorX != x || cursorY != y)
                {
                    sb.Append($"\x1b[{y + 1};{x + 1}H");
                    cursorX = x;
                    cursorY = y;
                }

                if (cellColor != _cursorColor)
                {
                    sb.Append(ThemeColors.Reset);
                    if (cellColor != ThemeColors.Reset)
                        sb.Append(cellColor);
                    _cursorColor = cellColor;
                }

                bool isWide = x + 1 < _width && buffer[x + 1, y].IsContinuation;
                sb.Append(bufCell.Char.ToString());
                _front[x, y] = bufCell;
                dirty[x, y] = false;

                if (isWide)
                {
                    _front[x + 1, y] = buffer[x + 1, y];
                    dirty[x + 1, y] = false;
                    cursorX = x + 2;
                }
                else
                    cursorX = x + 1;
                cursorY = y;
            }
        }

        // // --- 4. Cursor real ---
        // if (CursorVisible && CursorPos.HasValue
        //     && (cursorX != CursorPos.Value.X || cursorY != CursorPos.Value.Y))
        // {
        //     sb.Append($"\x1b[{CursorPos.Value.Y + 1};{CursorPos.Value.X + 1}H");
        // }
        // _lastCursorPos = CursorPos;

        // if (_lastCursorVisible != CursorVisible)
        // {
        //     sb.Append(CursorVisible ? "\x1b[?25h" : "\x1b[?25l");
        //     _lastCursorVisible = CursorVisible;
        // }

        var output = sb.Length > 0 ? sb.ToString() : null;

        if (output != null)
            Console.Write(output);
    }

    internal void Resize(ushort width, ushort height)
    {
        if (width != _width || height != _height)
        {
            _front = new Cell[width, height];
            _terminalSizeChanged = true;
            _width = width;
            _height = height;
        }
    }
}
