/* SPDX-License-Identifier: MPL-2.0
 * Copyright (c) 2026 1R1an1 */
using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TermFlow.Terminal;

namespace TermFlow.Core;

/// <summary>
/// Motor de inicialización de la consola: configura encoding, ANSI nativo en Windows
/// y gestiona la entrada/salida del modo pantalla completa (alternate buffer + mouse).
/// </summary>
public static class Engine
{
    // Imports nativos de Windows para forzar el soporte ANSI

    /// <summary>
    /// Obtiene el handle de un flujo estándar de la consola (entrada/salida/error).
    /// </summary>
    /// <param name="nStdHandle">Identificador del flujo (-11 = stdout, -12 = stdin, -13 = stderr).</param>
    /// <returns>Puntero al handle solicitado.</returns>
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int nStdHandle);

    /// <summary>
    /// Consulta el modo actual de procesamiento de la consola.
    /// </summary>
    /// <param name="hConsoleHandle">Handle de la consola devuelto por <see cref="GetStdHandle"/>.</param>
    /// <param name="lpMode">Recibe las flags de modo activas.</param>
    /// <returns><c>true</c> si la operación tuvo éxito.</returns>
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetConsoleMode(IntPtr hConsoleHandle, out uint lpMode);

    /// <summary>
    /// Establece el modo de procesamiento de la consola (habilita VT/ANSI).
    /// </summary>
    /// <param name="hConsoleHandle">Handle de la consola.</param>
    /// <param name="dwMode">Nuevas flags de modo a aplicar.</param>
    /// <returns><c>true</c> si la operación tuvo éxito.</returns>
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetConsoleMode(IntPtr hConsoleHandle, uint dwMode);

    private const int STD_OUTPUT_HANDLE = -11;
    private const uint ENABLE_VIRTUAL_TERMINAL_PROCESSING = 0x0004;

    private static bool isInitialized = false;
    private static bool isRunning = false;

    /// <summary>
    /// Inicializa encoding UTF-8, activa secuencias ANSI en Windows y registra hooks
    /// de limpieza (ProcessExit y CancelKeyPress) para restaurar la consola al salir.
    /// Debe llamarse una sola vez al inicio del programa.
    /// </summary>
    private static void Setup()
    {
        // 1. Forzar encoding UTF-8 en ambos flujos para soporte total de caracteres especiales
        Console.OutputEncoding = Encoding.UTF8;
        Console.InputEncoding = Encoding.UTF8;

        // 2. Si estamos en Windows, activamos el procesamiento VT nativo
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            IntPtr handle = GetStdHandle(STD_OUTPUT_HANDLE);
            if (handle != IntPtr.Zero)
            {
                if (GetConsoleMode(handle, out uint mode))
                {
                    mode |= ENABLE_VIRTUAL_TERMINAL_PROCESSING;
                    SetConsoleMode(handle, mode);
                }
            }
        }


        // Quitando la pantalla completa siempre antes de que se cierre la app
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { AlternateBuffer(false); CaptureMouse(false); };
        AppDomain.CurrentDomain.UnhandledException += (_, _) => { AlternateBuffer(false); CaptureMouse(false); };

        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = false;
            AlternateBuffer(false);
            CaptureMouse(false);
        };
        isInitialized = true;
    }

    public static void Run(Action<DefaultTerminal> action)
    {
        if (Interlocked.Exchange(ref isRunning, true))
            throw new InvalidOperationException("No puedes ejecutar Run/RunAsync mientras ya hay uno corriendo");

        if (!isInitialized)
            Setup();

        var term = new DefaultTerminal();
        try { action(term); }
        finally
        {
            term.Dispose();
            Interlocked.Exchange(ref isRunning, false);
        }
    }

    public static async Task RunAsync(Func<DefaultTerminal, Task> func)
    {
        if (Interlocked.Exchange(ref isRunning, true))
            throw new InvalidOperationException("No puedes ejecutar Run/RunAsync mientras ya hay uno corriendo");

        if (!isInitialized)
            Setup();

        var term = new DefaultTerminal();
        try { await func(term); }
        finally
        {
            term.Dispose();
            Interlocked.Exchange(ref isRunning, false);
        }
    }

    /// <summary>
    /// Activa o desactiva manualmente el alternate buffer sin tocar mouse ni cursor.
    /// Útil para limpiar la pantalla sin perder el estado de pantalla completa.
    /// </summary>
    /// <param name="active"><c>true</c> para activar, <c>false</c> para restaurar el buffer principal.</param>
    public static void AlternateBuffer(bool active) => Console.Write(active ? "\x1b[?1049h\x1b[2J" : "\x1b[?1049l");

    public static void CaptureMouse(bool enable) => Console.Write(enable ? "\x1b[?1000h\x1b[?1006h" : "\x1b[?1000l\x1b[?1006l");
}
