# Third-party notices

Astra Mixin's weaver and command-line distribution depend on [Mono.Cecil 0.11.6](https://www.nuget.org/packages/Mono.Cecil/0.11.6). The following notice is taken from its [license file](https://github.com/jbevain/cecil/blob/0.11.6/LICENSE.txt).

Copyright (c) 2008 - 2015 Jb Evain
Copyright (c) 2008 - 2011 Novell, Inc.

Permission is hereby granted, free of charge, to any person obtaining
a copy of this software and associated documentation files (the
"Software"), to deal in the Software without restriction, including
without limitation the rights to use, copy, modify, merge, publish,
distribute, sublicense, and/or sell copies of the Software, and to
permit persons to whom the Software is furnished to do so, subject to
the following conditions:

The above copyright notice and this permission notice shall be
included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,
EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE
LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION
OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION
WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.


## System.Composition.AttributedModel

The offline source distribution includes Microsoft's unmodified
[System.Composition.AttributedModel 11.0.0](https://www.nuget.org/packages/System.Composition.AttributedModel/11.0.0)
NuGet package for compiling the code fix provider. Its archive retains the upstream third-party notices.

© Microsoft Corporation. All rights reserved.

The MIT License (MIT)

Copyright (c) .NET Foundation and Contributors

All rights reserved.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

## Design references

The annotation and injection concepts draw inspiration from [SpongePowered Mixin](https://github.com/SpongePowered/Mixin). The same-compilation source composition API draws inspiration from [Minerals.AutoMixins](https://github.com/SzymonHalucha/Minerals.AutoMixins/tree/334c1fc3f2530c6032a9240233a863e6fae68540). The C# implementation in this project is original. Neither reference implementation is packaged or required.

Roslyn APIs are provided by the .NET SDK at build time. The analyzer and generator use the host compiler’s assemblies.
