using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("T6ContentTests")]
// The project's gameplay module lists this plugin in its AdditionalDependencies (BlackOps2CSharp.femproj): the server
// game (T6.Game) registers its builtins into the GSC VM and runs the plugin's loaded script instances.
[assembly: InternalsVisibleTo("BlackOps2CSharp")]

// The focused movement harness compiles the real client/view bridge against this provider.
[assembly: InternalsVisibleTo("MovementMathTests")]
