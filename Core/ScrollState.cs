/* SPDX-License-Identifier: MPL-2.0
 * Copyright (c) 2026 1R1an1 */
using System;
using TermFlow.Terminal;

namespace TermFlow.Core
{
    /// <summary>
    /// Pequeña estructura de estado que centraliza la matemática del scroll y cursor.
    /// </summary>
    public static class ScrollState
    {
        /// <summary>
        /// Actualiza la ventana del scroll.
        /// </summary>
        /// <param name="cursorPosition">Nueva posición del cursor.</param>
        /// <param name="currentScroll">El scroll anterior a actualizar.</param>
        /// <param name="totalItems">Cantidad total de ítems en la lista.</param>
        /// <param name="area">Area en la que estan los items.</param>
        public static void Update(ref int cursorPosition, ref int currentScroll, int totalItems, Rect area)
        {
            cursorPosition = Math.Clamp(cursorPosition, 0, Math.Max(totalItems - 1, 0));

            if (area.Height == 0)
                return;

            if (cursorPosition < currentScroll) currentScroll = cursorPosition;
            else if (cursorPosition >= currentScroll + area.Height) currentScroll = cursorPosition - area.Height + 1;
        }
    }
}
