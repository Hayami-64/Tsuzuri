using LingoLayer;
using LingoLayer.Desktop;

static class CadenceChecks
{
    static void Check(bool ok,string reason)
    {
        if(!ok)throw new Exception("OCR cadence: "+reason);
    }

    public static void Run()
    {
        var frame=new Pixels(new byte[32*16*4],32,16);
        var zone=new OcrZone(1,new(0,0,.5,1),"英语");
        var scanner=new RegionScanner((_,_)=>[]);
        var first=scanner.Next(frame,[zone],100);
        Check(first.Inferences==1 && scanner.NextDue==180,"default interval from capture start");
        // Capture took 18 ms, inference and presentation another 45 ms.
        Check(PollCadence.Delay(true,first.Inferences,scanner.NextDue,163)==17,"subtract all work");
        Check(PollCadence.Delay(true,1,scanner.NextDue,180)==1,"yield at deadline");
        Check(PollCadence.Delay(true,1,scanner.NextDue,203)==1,"no additional interval on overrun");
        var idle=scanner.Next(frame,[zone],204);
        Check(idle.Inferences==0 && scanner.NextDue==284,"unchanged frame reschedules without catch-up");
        Check(PollCadence.Delay(true,0,scanner.NextDue,210)==74,"idle screen delay");
        Check(PollCadence.Delay(true,0,810,210)==150,"bound long waits");
        Check(PollCadence.Delay(false,1,284,210)==1 && PollCadence.Delay(false,0,284,210)==28 &&
            PollCadence.Delay(false,0,243,238)==5,"window drain and short interval");

        scanner=new RegionScanner((_,_)=>[]);
        var fast=new OcrZone(2,new(.5,0,1,1),"日语",33);
        OcrZone[] both=[zone,fast];
        Check(scanner.Next(frame,both,300).Inferences==1 && scanner.NextDue==0,"unvisited zone ready");
        Check(PollCadence.Delay(true,1,scanner.NextDue,310)==1,"do not sleep past another zone");
        Check(scanner.Next(frame,both,311).Inferences==1 && scanner.NextDue==344,"fast zone scheduled");
        scanner.Next(frame,[zone,fast with {Paused=true}],344);
        Check(scanner.NextDue==380,"paused fast zone excluded");
        scanner.Next(frame,[zone with {Paused=true}],345);
        Check(scanner.NextDue==null && PollCadence.Delay(true,0,scanner.NextDue,345)==150,"paused backoff");
        var failed=new RegionScanner((_,_)=>throw new InvalidOperationException());
        Check(failed.Next(frame,[zone],400).Error!=null && failed.NextDue==null,"failed zone excluded");
        Console.WriteLine("OCR poll cadence PASS");
    }
}
