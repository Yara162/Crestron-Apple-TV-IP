using System;
using System.IO;
using Mono.Cecil;

// Usage: Internalize <assembly.dll> <namespace to keep public>
//
// SIMPL+ generates a header for every public type it can see in a SIMPL# library, nested types
// included, and cannot compile some of them (BouncyCastle's). ILRepack /internalize only hides
// top-level types, so this step makes every type outside the kept namespace internal, nested
// types included. The kept namespace (the module and its delegates) stays exactly as it was.
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length != 2)
        {
            Console.Error.WriteLine("usage: Internalize <assembly.dll> <namespace to keep public>");
            return 2;
        }
        string path = args[0], keep = args[1];
        string pdb = Path.ChangeExtension(path, ".pdb");
        bool symbols = File.Exists(pdb);

        // Read everything into memory so the assembly and its pdb can be written back to the same
        // paths: the DLL then records "AppleTV-IP.pdb", the name of the file that ships beside it.
        var reader = new ReaderParameters { InMemory = true, ReadSymbols = symbols };
        if (symbols) reader.SymbolStream = new MemoryStream(File.ReadAllBytes(pdb));

        int hidden = 0;
        using (var assembly = AssemblyDefinition.ReadAssembly(new MemoryStream(File.ReadAllBytes(path)), reader))
        {
            foreach (var type in assembly.MainModule.Types)
            {
                if (type.Namespace == keep || type.Name == "<Module>") continue;
                hidden += Hide(type);
            }
            assembly.Write(path, new WriterParameters { WriteSymbols = symbols });
        }
        Console.WriteLine("Internalize: " + hidden + " types made internal in " + Path.GetFileName(path) + "; kept " + keep);
        return 0;
    }

    private static int Hide(TypeDefinition type)
    {
        int count = 0;
        if (type.IsNested)
        {
            if (type.IsNestedPublic || type.IsNestedFamily || type.IsNestedFamilyOrAssembly)
            {
                type.Attributes = (type.Attributes & ~TypeAttributes.VisibilityMask) | TypeAttributes.NestedAssembly;
                count++;
            }
            // SIMPL+ also lists nested types under their namespace whatever their visibility, so two
            // nested types with the same name (BouncyCastle's Bmi1.X64 and Bmi2.X64) collide there.
            // Prefixing the outer type's name makes every nested name unique; compiler-generated
            // types (names with '<') are left alone.
            if (!type.Name.Contains("<") && !type.DeclaringType.Name.Contains("<"))
                type.Name = type.DeclaringType.Name + "_" + type.Name;
        }
        else if (type.IsPublic)
        {
            type.Attributes = (type.Attributes & ~TypeAttributes.VisibilityMask) | TypeAttributes.NotPublic;
            count++;
        }
        foreach (var nested in type.NestedTypes) count += Hide(nested);
        return count;
    }
}
