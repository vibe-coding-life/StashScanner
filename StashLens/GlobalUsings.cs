// Import only the common namespaces we actually need.
// .NET desktop implicit usings pull System.Windows.Forms names into WPF code,
// resulting in dozens of ambiguous types such as Button and MessageBox.
global using System;
global using System.Collections.Generic;
global using System.IO;
global using System.Linq;
global using System.Threading;
global using System.Threading.Tasks;
