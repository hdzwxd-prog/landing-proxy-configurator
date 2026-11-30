using System;
internal static class LoginBrowser {
    // The CLI already displays its manual authorization link in the SSH terminal.
    static int Main() {
        Console.Error.WriteLine("Use the CLI authorization link in your protected browser.");
        return 0;
    }
}
