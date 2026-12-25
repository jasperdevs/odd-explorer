using System.Text;
using OddExplorer.Engine;

// `oddex`: asks the running app through its pipe, or reads the saved index itself. See CommandLine in the engine.
try
{
    // Paths are printed as UTF-8 whatever the console's code page is, so pipes into other programs get them whole.
    Console.OutputEncoding = new UTF8Encoding(false);
}
catch (IOException)
{
    // No console to set it on (output goes to a file or a pipe): nothing to do.
}

using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = false };
int exit = CommandLine.Run(args, output, Console.Error);
output.Flush();
return exit;
