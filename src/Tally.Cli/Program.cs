using System.Text;
using Tally.Core.Automation;

Console.OutputEncoding = Encoding.UTF8;
var presets = CliRunner.ResolvePresetsDir(AppContext.BaseDirectory);
return CliRunner.Run(args, Console.Out, Console.Error, presets);
