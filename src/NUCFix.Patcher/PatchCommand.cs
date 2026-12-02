using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using Mono.Cecil;
using Mono.Cecil.Cil;

internal sealed class PatchSpec
{
    public string Version { get; set; }
    public string OriginalSha256 { get; set; }
    public int ExpectedSites { get; set; }
    public List<string> TargetInterfaces { get; set; }
    public List<string> CatchTypes { get; set; }
    public PowerWallSpec PowerWall { get; set; }
    public GpuPowerWallSpec GpuPowerWall { get; set; }
    public FanCurveSpec FanCurve { get; set; }
}

internal static class PatchCommand
{
    private static readonly string[] DefaultTargets = new string[]
    {
        "WCFService.IUniwillServiceCallback",
        "WCFService.IUniwillConsoleServiceCallback",
        "UniwillConsoleShell.IUniwillConsoleShell"
    };

    private static readonly Type[] DefaultCatches = new Type[]
    {
        typeof(System.Net.WebSockets.WebSocketException),
        typeof(System.ServiceModel.CommunicationException),
        typeof(TimeoutException),
        typeof(ObjectDisposedException)
    };

    public static int Rewrite(string input, string output, string originalSha256)
    {
        AssemblyDefinition asm = AssemblyDefinition.ReadAssembly(input, new ReaderParameters { ReadSymbols = false });
        string temp = output + ".tmp";
        asm.Write(temp, new WriterParameters { WriteSymbols = false });

        bool managedBackup = !string.IsNullOrEmpty(originalSha256);
        PlacementResult placement;
        try
        {
            placement = FilePlacement.Replace(temp, output, originalSha256, managedBackup, false);
        }
        catch (Exception ex)
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            Console.WriteLine("refused   : " + ex.Message);
            return 2;
        }

        Console.WriteLine("rewrite   : " + Path.GetFullPath(output));
        Console.WriteLine("sha256    : " + Native.Sha256(output));
        if (placement.BackupCreated)
        {
            Console.WriteLine("backup    : " + placement.BackupPath + " sha256 " + placement.BackupSha256);
        }
        else if (placement.BackupReused)
        {
            Console.WriteLine("backup    : kept existing " + placement.BackupPath);
        }
        return 0;
    }

    public static PatchSpec ReadSpec(string path)
    {
        JavaScriptSerializer serializer = new JavaScriptSerializer();
        return serializer.Deserialize<PatchSpec>(File.ReadAllText(path, Encoding.UTF8));
    }

    public static int Run(string input, string output, string specPath, bool noBackup)
    {
        if (!File.Exists(input))
        {
            Console.WriteLine("input not found: " + input);
            return 2;
        }

        string inputHash = Native.Sha256(input);
        HashSet<string> targets = new HashSet<string>(DefaultTargets, StringComparer.Ordinal);
        Type[] catchTypes = DefaultCatches;
        int expectedSites = 0;
        PatchSpec spec = null;

        if (specPath != null)
        {
            if (!File.Exists(specPath))
            {
                Console.WriteLine("spec not found: " + specPath);
                return 2;
            }

            spec = ReadSpec(specPath);

            if (!string.Equals(spec.OriginalSha256, inputHash, StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("refused   : original hash mismatch");
                Console.WriteLine("  spec    : " + spec.OriginalSha256);
                Console.WriteLine("  actual  : " + inputHash);
                return 2;
            }

            // catchTypes is fixed to DefaultCatches, so a divergent spec would be silently ignored.
            if (spec.CatchTypes != null)
            {
                bool same = spec.CatchTypes.Count == DefaultCatches.Length;
                for (int i = 0; same && i < DefaultCatches.Length; i++)
                    same = string.Equals(spec.CatchTypes[i], DefaultCatches[i].FullName, StringComparison.Ordinal);
                if (!same)
                {
                    Console.WriteLine("refused   : spec catch types differ from the supported set");
                    return 2;
                }
            }

            if (spec.TargetInterfaces != null && spec.TargetInterfaces.Count > 0)
            {
                targets = new HashSet<string>(spec.TargetInterfaces, StringComparer.Ordinal);
            }
            expectedSites = spec.ExpectedSites;
            Console.WriteLine("spec      : version " + spec.Version + ", expected sites " + spec.ExpectedSites);
        }

        Console.WriteLine("input     : " + input);
        Console.WriteLine("sha256    : " + inputHash);

        AssemblyDefinition asm;
        try
        {
            asm = AssemblyDefinition.ReadAssembly(input, new ReaderParameters { ReadSymbols = false });
        }
        catch (Exception ex)
        {
            Console.WriteLine("read failed: " + ex.GetType().Name + " " + ex.Message);
            return 2;
        }

        ModuleDefinition mod = asm.MainModule;
        TypeReference[] catchRefs = new TypeReference[catchTypes.Length];
        for (int i = 0; i < catchTypes.Length; i++)
        {
            catchRefs[i] = mod.ImportReference(catchTypes[i]);
        }
        HashSet<string> catchNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (TypeReference t in catchRefs)
        {
            catchNames.Add(t.FullName);
        }

        int methodsPatched = 0;
        int sitesPatched = 0;
        int methodsSkipped = 0;

        foreach (TypeDefinition type in AllTypes(mod))
        {
            foreach (MethodDefinition method in type.Methods)
            {
                if (!method.HasBody)
                {
                    continue;
                }

                List<Instruction> sites = FindSites(method, targets);
                if (sites.Count == 0)
                {
                    continue;
                }

                if (AlreadyPatched(method, catchNames))
                {
                    methodsSkipped++;
                    Console.WriteLine("skip      : " + Describe(type, method) + " (already guarded)");
                    continue;
                }

                int applied = 0;
                foreach (Instruction site in sites)
                {
                    if (ApplyGuard(method, site, catchRefs))
                    {
                        applied++;
                    }
                }

                if (applied > 0)
                {
                    methodsPatched++;
                    sitesPatched += applied;
                    if (method.Body.MaxStackSize < 8)
                    {
                        method.Body.MaxStackSize = 8;
                    }
                    Console.WriteLine("patched   : " + Describe(type, method) + " (" + applied + " site" + (applied == 1 ? "" : "s") + ")");
                }
            }
        }

        if (sitesPatched == 0)
        {
            Console.WriteLine("result    : nothing patched");
            return 1;
        }

        if (expectedSites > 0 && sitesPatched != expectedSites)
        {
            Console.WriteLine("refused   : site count mismatch, expected " + expectedSites + " got " + sitesPatched);
            Console.WriteLine("result    : output not written");
            return 2;
        }

        // Each patch kind is counted separately: merging them would trip the catch-site assertion
        // above, and a silent wall pass would ship a binary that looks patched but still writes
        // factory walls.
        int wallSites = 0;
        bool wallRan = spec != null && spec.PowerWall != null;
        if (wallRan)
        {
            string wallError;
            if (!PowerWallPatch.Apply(mod, spec.PowerWall, out wallSites, out wallError))
            {
                Console.WriteLine("refused   : power wall pass failed: " + wallError);
                Console.WriteLine("result    : output not written");
                return 2;
            }
            if (spec.PowerWall.ExpectedSites > 0 && wallSites != spec.PowerWall.ExpectedSites)
            {
                Console.WriteLine("refused   : wall site count mismatch, expected "
                    + spec.PowerWall.ExpectedSites + " got " + wallSites);
                Console.WriteLine("result    : output not written");
                return 2;
            }
        }

        int gpuSites = 0;
        bool gpuRan = spec != null && spec.GpuPowerWall != null;
        if (gpuRan)
        {
            string gpuError;
            if (!GpuPowerWallPatch.Apply(mod, spec.GpuPowerWall, out gpuSites, out gpuError))
            {
                Console.WriteLine("refused   : GPU power wall pass failed: " + gpuError);
                Console.WriteLine("result    : output not written");
                return 2;
            }
            if (spec.GpuPowerWall.ExpectedSites > 0 && gpuSites != spec.GpuPowerWall.ExpectedSites)
            {
                Console.WriteLine("refused   : GPU wall site count mismatch, expected "
                    + spec.GpuPowerWall.ExpectedSites + " got " + gpuSites);
                Console.WriteLine("result    : output not written");
                return 2;
            }
        }

        int fanSites = 0;
        bool fanRan = spec != null && spec.FanCurve != null;
        if (fanRan)
        {
            string fanError;
            if (!FanCurvePatch.Apply(mod, spec.FanCurve, out fanSites, out fanError))
            {
                Console.WriteLine("refused   : fan curve pass failed: " + fanError);
                Console.WriteLine("result    : output not written");
                return 2;
            }
            if (spec.FanCurve.ExpectedSites > 0 && fanSites != spec.FanCurve.ExpectedSites)
            {
                Console.WriteLine("refused   : fan curve site count mismatch, expected "
                    + spec.FanCurve.ExpectedSites + " got " + fanSites);
                Console.WriteLine("result    : output not written");
                return 2;
            }
        }

        string temp = output + ".tmp";
        try
        {
            asm.Write(temp, new WriterParameters { WriteSymbols = false });
        }
        catch (Exception ex)
        {
            Console.WriteLine("write failed: " + ex.GetType().Name + " " + ex.Message);
            return 2;
        }

        bool managedBackup = spec != null && !noBackup;
        PlacementResult placement;
        try
        {
            placement = FilePlacement.Replace(temp, output, spec == null ? null : spec.OriginalSha256,
                managedBackup, false);
        }
        catch (Exception ex)
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            Console.WriteLine("refused   : " + ex.Message);
            return 2;
        }

        Console.WriteLine();
        Console.WriteLine("methods   : " + methodsPatched + " patched, " + methodsSkipped + " already guarded");
        Console.WriteLine("sites     : " + sitesPatched);
        if (wallRan) Console.WriteLine("wallSites : " + wallSites);
        if (gpuRan) Console.WriteLine("gpuSites  : " + gpuSites);
        if (fanRan) Console.WriteLine("fanSites  : " + fanSites);
        if (placement.BackupCreated)
        {
            Console.WriteLine("backup    : " + placement.BackupPath + " sha256 " + placement.BackupSha256);
        }
        else if (placement.BackupReused)
        {
            Console.WriteLine("backup    : kept existing " + placement.BackupPath);
        }
        else if (managedBackup)
        {
            Console.WriteLine("backup    : skipped (" + placement.Note + ")");
        }
        Console.WriteLine("output    : " + Path.GetFullPath(output));
        Console.WriteLine("sha256    : " + Native.Sha256(output));
        return 0;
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

    private static string Describe(TypeDefinition type, MethodDefinition method)
    {
        return type.FullName + "::" + method.Name;
    }

    private static List<Instruction> FindSites(MethodDefinition method, HashSet<string> targets)
    {
        List<Instruction> sites = new List<Instruction>();
        foreach (Instruction ins in method.Body.Instructions)
        {
            if (ins.OpCode != OpCodes.Callvirt && ins.OpCode != OpCodes.Call && ins.OpCode != OpCodes.Calli)
            {
                continue;
            }

            MethodReference mr = ins.Operand as MethodReference;
            if (mr == null)
            {
                continue;
            }

            if (targets.Contains(mr.DeclaringType.FullName))
            {
                sites.Add(ins);
            }
        }
        return sites;
    }

    private static bool AlreadyPatched(MethodDefinition method, HashSet<string> catchNames)
    {
        if (!method.Body.HasExceptionHandlers)
        {
            return false;
        }

        foreach (ExceptionHandler handler in method.Body.ExceptionHandlers)
        {
            if (handler.CatchType != null && catchNames.Contains(handler.CatchType.FullName))
            {
                return true;
            }
        }
        return false;
    }

    private static bool ApplyGuard(MethodDefinition method, Instruction call, TypeReference[] catchTypes)
    {
        Instruction next = call.Next;
        if (next == null)
        {
            return false;
        }

        MethodReference mr = call.Operand as MethodReference;
        if (mr == null)
        {
            return false;
        }

        ILProcessor il = method.Body.GetILProcessor();
        List<Instruction> entryBranches = CollectBranchesTo(method, call);

        int argc = mr.Parameters.Count;
        VariableDefinition[] argLocals = new VariableDefinition[argc];
        for (int i = 0; i < argc; i++)
        {
            argLocals[i] = new VariableDefinition(mr.Parameters[i].ParameterType);
            method.Body.Variables.Add(argLocals[i]);
        }
        VariableDefinition receiver = new VariableDefinition(mr.DeclaringType);
        method.Body.Variables.Add(receiver);

        Instruction cursor = call.Previous;
        Instruction firstInserted = null;
        for (int i = argc - 1; i >= 0; i--)
        {
            Instruction store = Instruction.Create(OpCodes.Stloc, argLocals[i]);
            il.InsertAfter(cursor, store);
            cursor = store;
            if (firstInserted == null)
            {
                firstInserted = store;
            }
        }

        Instruction storeReceiver = Instruction.Create(OpCodes.Stloc, receiver);
        il.InsertAfter(cursor, storeReceiver);
        cursor = storeReceiver;
        if (firstInserted == null)
        {
            firstInserted = storeReceiver;
        }

        // branches that entered at the call now enter at the parking code
        Retarget(entryBranches, call, firstInserted);

        Instruction tryStart = Instruction.Create(OpCodes.Ldloc, receiver);
        il.InsertAfter(cursor, tryStart);
        cursor = tryStart;

        for (int i = 0; i < argc; i++)
        {
            Instruction load = Instruction.Create(OpCodes.Ldloc, argLocals[i]);
            il.InsertAfter(cursor, load);
            cursor = load;
        }

        bool returnsValue = mr.ReturnType != null && mr.ReturnType.FullName != "System.Void";
        Instruction endTarget;
        Instruction leaveNormal;
        VariableDefinition resultLocal = null;

        if (!returnsValue)
        {
            leaveNormal = Instruction.Create(OpCodes.Leave, next);
            il.InsertAfter(call, leaveNormal);
            endTarget = next;
        }
        else
        {
            VariableDefinition result = new VariableDefinition(mr.ReturnType);
            method.Body.Variables.Add(result);

            Instruction store = Instruction.Create(OpCodes.Stloc, result);
            il.InsertAfter(call, store);

            Instruction load = Instruction.Create(OpCodes.Ldloc, result);
            il.InsertBefore(next, load);

            leaveNormal = Instruction.Create(OpCodes.Leave, load);
            il.InsertAfter(store, leaveNormal);
            endTarget = load;

            resultLocal = result;
        }

        List<Instruction> starts = new List<Instruction>();
        Instruction handlerCursor = leaveNormal;
        foreach (TypeReference catchType in catchTypes)
        {
            Instruction pop = Instruction.Create(OpCodes.Pop);
            il.InsertAfter(handlerCursor, pop);
            handlerCursor = pop;

            if (returnsValue)
            {
                Instruction fallback = CreateDefault(mr.ReturnType);
                il.InsertAfter(handlerCursor, fallback);
                handlerCursor = fallback;

                Instruction storeDefault = Instruction.Create(OpCodes.Stloc, resultLocal);
                il.InsertAfter(handlerCursor, storeDefault);
                handlerCursor = storeDefault;
            }

            Instruction leave = Instruction.Create(OpCodes.Leave, endTarget);
            il.InsertAfter(handlerCursor, leave);
            handlerCursor = leave;
            starts.Add(pop);

            method.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
            {
                CatchType = catchType,
                TryStart = tryStart,
                TryEnd = leaveNormal,
                HandlerStart = pop,
                HandlerEnd = endTarget
            });
        }

        CloseHandlers(method, starts, endTarget);
        return true;
    }

    private static List<Instruction> CollectBranchesTo(MethodDefinition method, Instruction target)
    {
        List<Instruction> sources = new List<Instruction>();
        foreach (Instruction ins in method.Body.Instructions)
        {
            if (ins.Operand == target)
            {
                sources.Add(ins);
            }
        }
        return sources;
    }

    private static void Retarget(List<Instruction> sources, Instruction original, Instruction replacement)
    {
        foreach (Instruction ins in sources)
        {
            if (ins.Operand == original)
            {
                ins.Operand = replacement;
                continue;
            }

            Instruction[] table = ins.Operand as Instruction[];
            if (table != null)
            {
                for (int i = 0; i < table.Length; i++)
                {
                    if (table[i] == original)
                    {
                        table[i] = replacement;
                    }
                }
            }
        }
    }

    private static void CloseHandlers(MethodDefinition method, List<Instruction> starts, Instruction end)
    {
        if (starts.Count == 0)
        {
            return;
        }

        // the leave that exits the try must stay inside the protected region, and handler
        // regions must be contiguous with each other
        foreach (ExceptionHandler handler in method.Body.ExceptionHandlers)
        {
            handler.TryEnd = starts[0];

            int index = starts.IndexOf(handler.HandlerStart);
            if (index < 0)
            {
                continue;
            }
            handler.HandlerEnd = index + 1 < starts.Count ? starts[index + 1] : end;
        }
    }

    private static Instruction CreateDefault(TypeReference type)
    {
        string name = type.FullName;
        if (name == "System.Boolean" || name == "System.Int32" || name == "System.Int16" ||
            name == "System.Byte" || name == "System.SByte" || name == "System.Char" ||
            name == "System.UInt16" || name == "System.UInt32" || name == "System.Int64" ||
            name == "System.UInt64")
        {
            return Instruction.Create(OpCodes.Ldc_I4_0);
        }
        if (name == "System.Single")
        {
            return Instruction.Create(OpCodes.Ldc_R4, 0f);
        }
        if (name == "System.Double")
        {
            return Instruction.Create(OpCodes.Ldc_R8, 0d);
        }
        return Instruction.Create(OpCodes.Ldnull);
    }
}
