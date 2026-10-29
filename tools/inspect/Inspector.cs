using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;

internal static class Program
{
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        if (args.Length < 2)
        {
            Console.WriteLine("usage: Inspector <info|refs|types|contracts|il> <assembly> [filter] [method]");
            return 2;
        }

        string command = args[0];
        string path = args[1];
        string filter = args.Length > 2 ? args[2] : null;
        string methodFilter = args.Length > 3 ? args[3] : null;

        AssemblyDefinition asm = AssemblyDefinition.ReadAssembly(path, new ReaderParameters { ReadSymbols = false });
        ModuleDefinition mod = asm.MainModule;

        switch (command)
        {
            case "info":
                PrintInfo(asm, mod);
                break;
            case "refs":
                foreach (AssemblyNameReference r in asm.MainModule.AssemblyReferences)
                {
                    Console.WriteLine(r.FullName);
                }
                break;
            case "types":
                PrintTypes(mod, filter, false);
                break;
            case "typesall":
                PrintTypes(mod, filter, true);
                break;
            case "contracts":
                PrintContracts(mod);
                break;
            case "il":
                PrintIl(mod, filter, methodFilter);
                break;
            case "dc":
                PrintDataContracts(mod, filter);
                break;
            default:
                Console.WriteLine("unknown command: " + command);
                return 2;
        }

        return 0;
    }

    private static void PrintInfo(AssemblyDefinition asm, ModuleDefinition mod)
    {
        Console.WriteLine("Assembly : " + asm.FullName);
        Console.WriteLine("Runtime  : " + mod.Runtime);
        Console.WriteLine("MVID     : " + mod.Mvid);
        Console.WriteLine("Types    : " + mod.Types.Count);
        Console.WriteLine("Refs     : " + mod.AssemblyReferences.Count);
        Console.WriteLine("Resources: " + mod.Resources.Count);
        foreach (Resource r in mod.Resources)
        {
            Console.WriteLine("  res " + r.Name + " (" + r.ResourceType + ")");
        }
    }

    private static IEnumerable<TypeDefinition> AllTypes(ModuleDefinition mod)
    {
        foreach (TypeDefinition t in mod.Types)
        {
            yield return t;
            foreach (TypeDefinition n in Nested(t))
            {
                yield return n;
            }
        }
    }

    private static IEnumerable<TypeDefinition> Nested(TypeDefinition t)
    {
        foreach (TypeDefinition n in t.NestedTypes)
        {
            yield return n;
            foreach (TypeDefinition nn in Nested(n))
            {
                yield return nn;
            }
        }
    }

    private static void PrintTypes(ModuleDefinition mod, string filter, bool withMembers)
    {
        foreach (TypeDefinition t in AllTypes(mod))
        {
            if (filter != null && t.FullName.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
            {
                continue;
            }

            StringBuilder sb = new StringBuilder();
            sb.Append(t.FullName);
            if (t.BaseType != null)
            {
                sb.Append(" : ").Append(t.BaseType.FullName);
            }
            if (t.Interfaces.Count > 0)
            {
                sb.Append(" [").Append(string.Join(", ", t.Interfaces.Select(i => i.InterfaceType.FullName).ToArray())).Append("]");
            }

            string attrs = AttrNames(t.CustomAttributes);
            if (attrs.Length > 0)
            {
                sb.Append(" {").Append(attrs).Append("}");
            }
            Console.WriteLine(sb.ToString());

            if (withMembers)
            {
                foreach (MethodDefinition m in t.Methods)
                {
                    string ma = AttrNames(m.CustomAttributes);
                    Console.WriteLine("    " + Vis(m) + (m.IsStatic ? "static " : "") + m.ReturnType.Name + " " + m.Name + "(" +
                        string.Join(", ", m.Parameters.Select(p => p.ParameterType.Name + " " + p.Name).ToArray()) + ")" +
                        (ma.Length > 0 ? " {" + ma + "}" : ""));
                }
            }
        }
    }

    private static void PrintContracts(ModuleDefinition mod)
    {
        foreach (TypeDefinition t in AllTypes(mod))
        {
            if (IsInterfaceLike(t))
            {
                Console.WriteLine("TYPE " + t.FullName + " {" + AttrArgs(t.CustomAttributes) + "}");
                foreach (MethodDefinition m in t.Methods)
                {
                    Console.WriteLine("    " + m.ReturnType.FullName + " " + m.Name + "(" +
                        string.Join(", ", m.Parameters.Select(p => p.ParameterType.FullName + " " + p.Name).ToArray()) + ") {" +
                        AttrArgs(m.CustomAttributes) + "}");
                }
            }
        }
    }

    private static bool IsInterfaceLike(TypeDefinition t)
    {
        string a = AttrNames(t.CustomAttributes);
        if (a.IndexOf("ServiceContract", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            return true;
        }
        foreach (MethodDefinition m in t.Methods)
        {
            if (AttrNames(m.CustomAttributes).IndexOf("OperationContract", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
        }
        return false;
    }

    private static string AttrNames(Mono.Collections.Generic.Collection<CustomAttribute> attrs)
    {
        List<string> names = new List<string>();
        foreach (CustomAttribute a in attrs)
        {
            names.Add(a.AttributeType.Name);
        }
        return string.Join(", ", names.ToArray());
    }

    private static string Vis(MethodDefinition m)
    {
        if (m.IsPublic) return "public ";
        if (m.IsPrivate) return "private ";
        if (m.IsFamily) return "protected ";
        return "internal ";
    }

    private static void PrintDataContracts(ModuleDefinition mod, string filter)
    {
        foreach (TypeDefinition t in AllTypes(mod))
        {
            bool hasDc = HasAttr(t.CustomAttributes, "DataContract");
            bool isEnum = t.IsEnum;
            bool forced = filter != null && t.FullName.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;
            if (!hasDc && !isEnum && !forced) continue;
            if (!forced && filter != null) continue;

            Console.WriteLine("TYPE " + t.FullName + (isEnum ? " enum" : "") + " {" + AttrArgs(t.CustomAttributes) + "}");
            if (isEnum)
            {
                foreach (FieldDefinition f in t.Fields)
                {
                    if (!f.IsStatic) { Console.WriteLine("    value " + f.Name + " = " + f.Constant); continue; }
                    if (f.Name == "value__") continue;
                    Console.WriteLine("    entry " + f.Name + " = " + f.Constant);
                }
                continue;
            }
            foreach (FieldDefinition f in t.Fields)
            {
                if (f.IsStatic) continue;
                Console.WriteLine("    field " + f.FieldType.FullName + " " + f.Name + " {" + AttrArgs(f.CustomAttributes) + "}");
            }
            foreach (PropertyDefinition p in t.Properties)
            {
                Console.WriteLine("    prop " + p.PropertyType.FullName + " " + p.Name + " {" + AttrArgs(p.CustomAttributes) + "}");
            }
        }
    }

    private static bool HasAttr(Mono.Collections.Generic.Collection<CustomAttribute> attrs, string name)
    {
        foreach (CustomAttribute a in attrs)
        {
            if (a.AttributeType.Name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0) return true;
        }
        return false;
    }

    private static string AttrArgs(Mono.Collections.Generic.Collection<CustomAttribute> attrs)
    {
        List<string> parts = new List<string>();
        foreach (CustomAttribute a in attrs)
        {
            if (a.AttributeType.Name.IndexOf("Data", StringComparison.OrdinalIgnoreCase) < 0 &&
                a.AttributeType.Name.IndexOf("Contract", StringComparison.OrdinalIgnoreCase) < 0) continue;
            StringBuilder sb = new StringBuilder(a.AttributeType.Name);
            List<string> kv = new List<string>();
            foreach (CustomAttributeArgument arg in a.ConstructorArguments)
            {
                kv.Add(FormatArg(arg));
            }
            foreach (Mono.Cecil.CustomAttributeNamedArgument na in a.Properties)
            {
                kv.Add(na.Name + "=" + FormatArg(na.Argument));
            }
            foreach (Mono.Cecil.CustomAttributeNamedArgument na in a.Fields)
            {
                kv.Add(na.Name + "=" + FormatArg(na.Argument));
            }
            if (kv.Count > 0) sb.Append("(").Append(string.Join(", ", kv.ToArray())).Append(")");
            parts.Add(sb.ToString());
        }
        return string.Join(", ", parts.ToArray());
    }

    private static string FormatArg(CustomAttributeArgument arg)
    {
        if (arg.Value == null) return "null";
        if (arg.Value is CustomAttributeArgument[])
        {
            List<string> items = new List<string>();
            foreach (CustomAttributeArgument a in (CustomAttributeArgument[])arg.Value) items.Add(FormatArg(a));
            return "[" + string.Join(", ", items.ToArray()) + "]";
        }
        return arg.Value.ToString();
    }

    private static void PrintIl(ModuleDefinition mod, string typeFilter, string methodFilter)
    {
        bool found = false;
        foreach (TypeDefinition t in AllTypes(mod))
        {
            if (typeFilter != null && t.FullName.IndexOf(typeFilter, StringComparison.OrdinalIgnoreCase) < 0)
            {
                continue;
            }

            foreach (MethodDefinition m in t.Methods)
            {
                if (methodFilter != null && m.Name.IndexOf(methodFilter, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                found = true;
                Console.WriteLine("=== " + t.FullName + "::" + m.Name + " (" + m.ReturnType.Name + ") ===");
                if (!m.HasBody)
                {
                    Console.WriteLine("  <no body>");
                    continue;
                }

                foreach (VariableDefinition v in m.Body.Variables)
                {
                    Console.WriteLine("  .local " + v.Index + " " + v.VariableType.Name);
                }

                foreach (Instruction ins in m.Body.Instructions)
                {
                    Console.WriteLine("  IL_" + ins.Offset.ToString("X4") + " " + ins.OpCode.Name +
                        (ins.Operand != null ? " " + FormatOperand(ins.Operand) : ""));
                }

                if (m.Body.HasExceptionHandlers)
                {
                    Console.WriteLine("  .try");
                    foreach (ExceptionHandler h in m.Body.ExceptionHandlers)
                    {
                        Console.WriteLine("  handler " + h.HandlerType + " try[" + Offset(h.TryStart) + ".." + Offset(h.TryEnd) + "] " +
                            "handler[" + Offset(h.HandlerStart) + ".." + Offset(h.HandlerEnd) + "] catch=" +
                            (h.CatchType != null ? h.CatchType.FullName : "-"));
                    }
                }
                Console.WriteLine();
            }
        }

        if (!found)
        {
            Console.WriteLine("no match");
        }
    }

    private static string Offset(Instruction i)
    {
        return i == null ? "-" : "IL_" + i.Offset.ToString("X4");
    }

    private static string FormatOperand(object operand)
    {
        if (operand is string)
        {
            return "\"" + operand + "\"";
        }
        if (operand is Instruction)
        {
            return "-> " + Offset((Instruction)operand);
        }
        if (operand is Instruction[])
        {
            return "-> [" + string.Join(", ", ((Instruction[])operand).Select(Offset).ToArray()) + "]";
        }
        if (operand is MethodReference)
        {
            MethodReference mr = (MethodReference)operand;
            return mr.DeclaringType.FullName + "::" + mr.Name + "(" +
                string.Join(", ", mr.Parameters.Select(p => p.ParameterType.Name).ToArray()) + ")";
        }
        if (operand is FieldReference)
        {
            FieldReference fr = (FieldReference)operand;
            return fr.DeclaringType.FullName + "::" + fr.Name;
        }
        if (operand is TypeReference)
        {
            return ((TypeReference)operand).FullName;
        }
        if (operand is VariableDefinition)
        {
            return "V_" + ((VariableDefinition)operand).Index;
        }
        return operand.ToString();
    }
}
