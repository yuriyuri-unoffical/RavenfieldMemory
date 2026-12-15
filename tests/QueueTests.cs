// Compile with src/Queue/*.cs. Pass the two assembly directories as arguments.
// A third optional directory enables a read-only local RFC census.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RavenfieldMemory;

static class QueueTests
{
    static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs ev) {
            foreach (string dir in args.Take(2))
            {
                string dll = Path.Combine(dir, new AssemblyName(ev.Name).Name + ".dll");
                if (File.Exists(dll)) return Assembly.LoadFrom(dll);
            }
            return null;
        };
        CheckHeaders();
        CheckQueue();
        CheckTracker();
        if (args.Length == 3) Census(args[2]);
        return 0;
    }

    sealed class Listener
    {
        public void Handler() { }
        public void Other() { }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void CheckTracker()
    {
        var subscriber = new Listener();
        Action call = subscriber.Handler;
        Action another = new Listener().Handler;
        Action other = subscriber.Other;
        var key = call.Method;
        Check(TrackerGuard.AlreadyAttached(another + call + other, call, subscriber, key));
        Check(!TrackerGuard.AlreadyAttached(another + other, call, subscriber, key));
        Check(!TrackerGuard.AlreadyAttached(another + call, another, subscriber, key));
        Check(!TrackerGuard.AlreadyAttached(other, other, subscriber, key));
        Check(!TrackerGuard.AlreadyAttached(call, other + call, subscriber, key));
        Check(!TrackerGuard.AlreadyAttached(null, call, subscriber, key));
        ILGenerator generator;
        var method = AccessTools.DeclaredMethod(typeof(ActorManager), "StartGame", Type.EmptyTypes);
        var before = PatchProcessor.GetOriginalInstructions(method, out generator);
        var patched = TrackerGuard.Rewrite(before).ToList();
        Check(patched.Count == before.Count && patched.Zip(before, (x,y)=>ReferenceEquals(x,y) ? 0 : 1).Sum() == 1);
        Check(patched.Count(i=>i.Calls(typeof(TrackerGuard).GetMethod("Subscribe"))) == 1);
        bool refused = false;
        try { TrackerGuard.Rewrite(patched).ToList(); } catch (MissingMethodException) { refused = true; }
        Check(refused);
        Console.WriteLine("Tracker call site, other targets, multicast delegates and duplicate patch checks passed.");
    }

    static void Check(bool value)
    {
        if (!value) throw new Exception("queue regression");
    }

    static void Put(List<byte> data, long n, int width)
    {
        for (int i = width-1; i >= 0; --i) data.Add((byte)(n >> (8*i)));
    }

    static void Align(List<byte> data)
    {
        while (data.Count % 16 != 0) data.Add(0);
    }

    static byte[] Fixture(int version, bool tail, int codec)
    {
        var table = new List<byte>(new byte[16]);
        Put(table,2,4);
        Put(table,32,4); Put(table,32,4); Put(table,0,2);
        Put(table,1000,4); Put(table,24,4); Put(table,65,2);
        Put(table,1,4);
        Put(table,0,8); Put(table,1032,8); Put(table,4,4); Put(table,0x7800,2);
        int size = table.Count;
        if (codec != 0)
        {
            // One literal and an overlapping match of 15 zeroes.
            table.RemoveRange(0,16);
            table.InsertRange(0,new byte[]{0x1b,0,1,0,0xf0,(byte)(size-16-15)});
        }
        var data = new List<byte>(System.Text.Encoding.ASCII.GetBytes("UnityFS\0"));
        Put(data,version,4); Put(data,0x61006200,4);
        Put(data,0,8); Put(data,table.Count,4); Put(data,size,4);
        Put(data,64|codec|(tail?128:0)|(version==8?512:0),4);
        if (version >= 7) Align(data);
        if (!tail) data.AddRange(table);
        if (version == 8) Align(data);
        data.AddRange(new byte[56]);
        if (tail) data.AddRange(table);
        data[23] = (byte)data.Count;
        return data.ToArray();
    }

    static long Inspect(byte[] data)
    {
        using (var stream = new MemoryStream(data,false)) return UnityFsSize.Inspect(stream);
    }

    static void CheckHeaders()
    {
        for (int version=6; version<=8; ++version)
        foreach (bool end in new[]{false,true})
        foreach (int codec in new[]{0,2,3})
        {
            var data=Fixture(version,end,codec);
            Check(Inspect(data)==1032);
            for (int i=0;i<data.Length;++i) Check(Inspect(data.Take(i).ToArray())==0);
        }
        foreach (int index in new[]{0,11,16,24,28,32,36+16,36+24,36+29,36+40,36+44,36+52,36+60,36+65})
        {
            byte[] broken=Fixture(6,false,0);
            broken[index]=255;
            Check(Inspect(broken)==0);
        }
        byte[] bad=Fixture(6,false,3);
        bad[38]=0;
        Check(Inspect(bad)==0);
        Console.WriteLine("PASS UnityFS 18 variants, truncation and malformed lengths/offsets");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void PressureChecks()
    {
        const ulong mib = 1048576;
        var gate = new LoadPressure(1536,3072,1536);
        Check(gate.Check(true,4000*mib,4000*mib,20,0)==LoadPressure.Decision.Proceed);
        Check(gate.Check(true,2000*mib,1900*mib,20,1)==LoadPressure.Decision.Drain);
        for(int i=0;i<30;i++)
            Check(gate.Check(true,1500*mib,1900*mib,20,0)==LoadPressure.Decision.Pause);
        Check(gate.Waiting && gate.Pauses==1);
        Check(gate.Check(true,1600*mib,3000*mib,100*1048576L,0)==LoadPressure.Decision.Pause);
        Check(gate.Check(true,1636*mib,3000*mib,100*1048576L,0)==LoadPressure.Decision.Proceed);
        Check(!gate.Waiting);
        Check(gate.Check(true,6000*mib,5400*mib,1000*1048576L,0)==LoadPressure.Decision.Proceed);
        Check(gate.Check(true,8000*mib,1500*mib,0,0)==LoadPressure.Decision.Pause);
        Check(gate.Check(true,8000*mib,3500*mib,0,0)==LoadPressure.Decision.Proceed);
        Check(gate.Check(false,0,0,42,1)==LoadPressure.Decision.Drain);
        Check(gate.Check(false,0,0,42,0)==LoadPressure.Decision.Proceed);
        Check(gate.Check(true,mib,1024*mib,long.MaxValue,0)==LoadPressure.Decision.Pause);
        var workers = new[]{new LoadModWorker(),new LoadModWorker()};
        var big=new FileInfo("large.rfc");
        var small=new FileInfo("sample.rfc");
        var run = new Admission.Run(2, 256L<<20, delegate(FileInfo f){return (f==big ? 101L : 10L)<<20;});
        var policy = new LoadPressure(1,1,1);
        Check(run.Admit(big,workers,0,policy));
        workers[0].state=LoadModWorker.State.ReadDisk;
        Check(!run.Admit(small,workers,1,policy));
        workers[0].state=LoadModWorker.State.Success;
        Check(run.Admit(small,workers,1,policy));
        workers[1].state=LoadModWorker.State.ReadDisk;
        Check(!run.Admit(big,workers,0,policy));
        string scratch=Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        var first = new FileInfo(Path.Combine(scratch,"left.rfc"));
        var other = new FileInfo(Path.Combine(scratch,"right.rfc"));
        try
        {
            File.WriteAllBytes(first.FullName,Fixture(6,false,0));
            var bytes=Fixture(8,true,0);
            bytes[bytes.Length-2]=(byte)'X';
            File.WriteAllBytes(other.FullName,bytes);
            workers[0].state=workers[1].state=LoadModWorker.State.Success;
            var guard = new Admission.Run(2, 256L<<20, null);
            Check(guard.Admit(first,workers,0));
            workers[0].state=LoadModWorker.State.ReadDisk;
            Check(!guard.Admit(other,workers,1));
            Check(guard.Report().Contains("nameWaitChecks=1"));
            workers[0].state=LoadModWorker.State.Success;
            Check(guard.Admit(other,workers,1));
            bytes[bytes.Length-2]=(byte)'y';
            File.WriteAllBytes(other.FullName,bytes);
            workers[0].state=LoadModWorker.State.ReadDisk;
            Check(guard.Admit(other,workers,1));
            File.WriteAllText(other.FullName+".patch","");
            bool hasPatch;
            Check(UnityFsSize.Measure(other,null,out hasPatch)==1032 && hasPatch);
            Check(!guard.Admit(other,workers,1));
            workers[0].state=LoadModWorker.State.Success;
            Check(guard.Admit(other,workers,1));
            workers[1].state=LoadModWorker.State.ReadDisk;
            Check(!guard.Admit(first,workers,0));
            var low = new LoadPressure(1536,3072,1536);
            Check(low.Check(true,1650*mib,4096*mib,148231508,0)==LoadPressure.Decision.Pause);
        }
        finally
        {
            File.Delete(first.FullName);
            File.Delete(other.FullName+".patch");
            File.Delete(other.FullName);
            Directory.Delete(scratch);
        }
        Console.WriteLine("PASS duplicate UnityFS file name held until owner completes");
        Console.WriteLine("PASS system pressure, warning/drain, pause/recovery and exclusive decodes");
    }

    static void AutoProtection()
    {
        var files = new Queue<FileInfo>(new[] { new FileInfo("known.rfc"), new FileInfo("new.rfc") });
        var settings = new LoadPressure(1536,3072,1536);
        int probes = 0;
        try
        {
            Admission.ProtectQueue = delegate(Queue<FileInfo> q) { ++probes; return q.Count > 1; };
            var guarded = Admission.Run.Begin(files, 2, int.MaxValue, settings, false);
            Check(probes == 1 && files.Count == 2 && !guarded.Native && guarded.Policy != null);
            Check(guarded.Report().Contains("limitBytes=268435456"));
            files.Dequeue();
            var pass = Admission.Run.Begin(files, 2, int.MaxValue, settings, false);
            Check(probes == 2 && pass.Native && pass.Policy == null);
            Check(!Admission.Run.Begin(files, 2, int.MaxValue, settings, true).Native);
            Check(!Admission.Run.Begin(files, 2, 128, settings, false).Native);
            Admission.Prepare = delegate(Queue<FileInfo> q) {};
            Check(!Admission.Run.Begin(files, 2, int.MaxValue, settings, false).Native);
            Admission.ProtectQueue = null;
            var forced = Admission.Run.Begin(files, 2, 128, settings, false);
            Check(!forced.Native && forced.Report().Contains("limitBytes=134217728") &&
                forced.Policy != null && !ReferenceEquals(forced.Policy, guarded.Policy));
            // A known catalog entry avoids charging full RFC decode cost,
            // but its dispatch still passes both memory reserve checks.
            var worker = new[]{new LoadModWorker()};
            var run = new Admission.Run(1, 256L<<20, delegate(FileInfo f){ return long.MaxValue; });
            Admission.ColdHit = delegate(FileInfo f){ return f.Name == "known.rfc"; };
            var low = new LoadPressure(1,1,1);
            Check(run.Admit(new FileInfo("known.rfc"),worker,0,low));
            Check(!run.Admit(files.Peek(),worker,0,low) && low.Waiting);
        }
        finally { Admission.Shutdown(); }
        Console.WriteLine("PASS automatic queue guard, native warm queue, cache/budget preservation and cold cost");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void CheckQueue()
    {
        PressureChecks();
        AutoProtection();
        Admission.Install(null,0);
        Check(Admission.Permit(true,null,null,-1) && !Admission.Permit(false,null,null,-1));
        var workers = new[]{new LoadModWorker(),new LoadModWorker(),new LoadModWorker()};
        var a=new FileInfo(Path.Combine("a","same.rfc"));
        var b=new FileInfo(Path.Combine("b","nested","same.rfc"));
        var unknown=new FileInfo("empty.rfc");
        var big=new FileInfo("big.rfc");
        var files=new Queue<FileInfo>(new[]{a,b,unknown,big,a});
        int reads=0;
        var run=new Admission.Run(3,100,delegate(FileInfo f) {
            ++reads;
            return f==a?70L:f==b?30L:f==big?long.MaxValue:0L;
        });
        Check(run.Admit(files.Dequeue(),workers,0));
        workers[0].state=LoadModWorker.State.AwaitDisk;
        Check(run.Admit(files.Dequeue(),workers,1));
        workers[1].state=LoadModWorker.State.ReadDisk;
        for(int n=0;n<100;++n) Check(!run.Admit(files.Peek(),workers,2));
        Check(reads==3 && files.Peek()==unknown);
        workers[1].state=LoadModWorker.State.Failed;
        Check(!run.Admit(files.Peek(),workers,2));
        workers[0].state=LoadModWorker.State.Success;
        Check(run.Admit(files.Dequeue(),workers,2));
        workers[2].state=LoadModWorker.State.AwaitLoadContent;
        Check(!run.Admit(files.Peek(),workers,1));
        workers[2].state=LoadModWorker.State.Failed;
        Check(run.Admit(files.Dequeue(),workers,1));
        workers[1].state=LoadModWorker.State.LoadContent;
        Check(!run.Admit(files.Peek(),workers,0));
        workers[1].state=LoadModWorker.State.Success;
        Check(run.Admit(files.Dequeue(),workers,0) && files.Count==0 && reads==5);
        Check(run.Report().Contains("unknownSolo=1 oversizedSolo=1 maxConcurrent=2"));
        Console.WriteLine("PASS FIFO, exclusive unknown/oversized, failures and one read per head");

        Check(StartupPolicy.VerifiedBuild(typeof(ModManager).Module.ModuleVersionId));
        var method=Admission.Dispatcher();
        Check(method.DeclaringType.DeclaringType==typeof(ModManager) &&
              typeof(System.Collections.IEnumerator).IsAssignableFrom(method.DeclaringType));
        ILGenerator generator;
        var before=PatchProcessor.GetOriginalInstructions(method,out generator);
        var after=Admission.Patch(before).ToList();
        int pos=after.FindIndex(i=>i.Calls(typeof(Admission).GetMethod("Permit")));
        Check(pos>6 && after.Count==before.Count+7 &&
              before.SequenceEqual(after.Take(pos-6).Concat(after.Skip(pos+1))) &&
              after[pos+4].Calls(typeof(Queue<FileInfo>).GetMethod("Dequeue")));
        var shifted=new[] { new CodeInstruction(OpCodes.Nop) }.Concat(before).ToList();
        Check(Admission.Patch(shifted).Count()==shifted.Count+7);
        int ready=before.FindIndex(i=>i.Calls(AccessTools.DeclaredMethod(typeof(LoadModWorker),"IsReadyToAcceptNewItem")));
        var compact=before.ToList();
        compact[ready-2]=new CodeInstruction(OpCodes.Ldloc_0);
        var compactAfter=Admission.Patch(compact).ToList();
        Check(compactAfter[pos-1].opcode==OpCodes.Ldloc_0);
        var mismatch=before.ToList();
        mismatch[ready+4]=new CodeInstruction(OpCodes.Nop);
        var badSlot=before.ToList();
        badSlot[ready-2]=new CodeInstruction(OpCodes.Ldloca_S,before[ready-2].operand);
        var branchTarget=before.Select(c=>new CodeInstruction(c)).ToList();
        branchTarget[ready+1].labels.Add(generator.DefineLabel());
        foreach(var invalid in new[] { after, mismatch, badSlot, branchTarget, before.Concat(before).ToList() })
        {
            bool refused=false;
            try { Admission.Patch(invalid).ToList(); } catch (InvalidOperationException) { refused=true; }
            Check(refused);
        }
        Admission.Shutdown();
        Console.WriteLine("PASS dispatcher iterator, relocated IL, slot encoding, conflicts and double-patch rejection");
    }

    static void Census(string dir)
    {
        int parsed=0, unknown=0, patched=0;
        long sum=0;
        foreach (string f in Directory.EnumerateFiles(dir,"*.rfc",SearchOption.AllDirectories))
        {
            long n;
            using (var input=File.OpenRead(f)) n=UnityFsSize.Inspect(input);
            if (n==0) ++unknown;
            else { ++parsed; sum+=n; }
            if (File.Exists(f+".patch")) ++patched;
        }
        Console.WriteLine("Local headers parsed={0} unknown={1} patched={2} bytes={3}",parsed,unknown,patched,sum);
    }
}
