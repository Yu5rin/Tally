using System.Text;
using Tally.Core.Automation;

Console.OutputEncoding = Encoding.UTF8;
var presets = Path.Combine(AppContext.BaseDirectory, "presets");
return CliRunner.Run(args, Console.Out, Console.Error, presets);
