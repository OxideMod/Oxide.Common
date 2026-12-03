using System;

namespace System.Runtime.CompilerServices;

// The runtime looks for this attribute by name and lets the assembly use the non-public members of the named one
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class IgnoresAccessChecksToAttribute : Attribute
{
    public string AssemblyName { get; }

    public IgnoresAccessChecksToAttribute(string assemblyName)
    {
        AssemblyName = assemblyName;
    }
}
