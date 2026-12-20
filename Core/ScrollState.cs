/* SPDX-License-Identifier: MPL-2.0
 * Copyright (c) 2026 1R1an1 */
using System;
using TermFlow.Terminal;

namespace TermFlow.Core
{
    /// <summary>
    /// Pequeña estructura de estado que centraliza la matemática del scroll y cursor.
    /// </summary>
    public struct ScrollState
    {
        /// <summary>Desplazamiento actual de la ventana visible (índice del primer item mostrado).</summary>
        private int scroll;

        /// <summary>
        /// Actualiza la ventana del scroll.
        /// </summary>
        /// <param name="cursorPosition">Nueva posición del cursor.</param>
        /// <param name="totalItems">Cantidad total de ítems en la lista.</param>
        /// <param name="area">Area en la que estan los items.</param>
        /// <returns>Devuelve el scroll actual.</returns>
        public int Update(ref int cursorPosition, int totalItems, Rect area)
        {
            cursorPosition = Math.Clamp(cursorPosition, 0, Math.Max(totalItems - 1, 0));

            if (area.Height == 0)
                return scroll;

            if (cursorPosition < scroll) scroll = cursorPosition;
            else if (cursorPosition >= scroll + area.Height) scroll = cursorPosition - area.Height + 1;
            return scroll;
        }
    }
}
