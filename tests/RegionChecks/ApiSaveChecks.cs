using System.IO;
using System.Windows.Threading;
using LingoLayer.Desktop;

static class ApiSaveChecks
{
    public static void Run()
    {
        const string address="https://first.invalid/v1",replacement="https://second.invalid/v1";
        const string model="test-model",key="synthetic-not-a-key",rpm="137";
        var temp=Directory.CreateTempSubdirectory("lingo-api-save-");
        var path=Path.Combine(temp.FullName,"settings.dat");
        var snapshot=Path.Combine(temp.FullName,"before-close.dat");
        void WithWindow(Action<MainWindow> test,string? source=null)
        {
            var ui=new MainWindow(source??path){ZoneRoot=temp.FullName};
            try {test(ui);}
            finally {ui.Close();}
        }
        static void Drain()=>Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
        // Check before Close: the exit save must not mask a missing change handler.
        LocalSettings Saved()
        {
            Drain();
            return LocalSettings.Load(path);
        }
        static void Check(bool ok,string reason)
        {
            if(!ok)throw new Exception("API settings: "+reason);
        }
        static void CheckProfile(MainWindow ui)
        {
            Check(ui.Mode.SelectedIndex==1 && ui.Endpoint.Text==address && ui.Model.Text==model &&
                ui.Secret.Password==key && ui.Rpm.Text==rpm,"custom profile not restored");
        }
        static void CheckKeyless(MainWindow ui,int index)
        {
            Check(ui.Mode.SelectedIndex==index && ui.Secret.Password=="" && ui.Model.Text=="",
                $"expected mode index {index} without custom fields");
        }
        static void CheckSavedMode(LocalSettings settings,int mode)
        {
            Check(settings.Mode==mode && settings is {CustomKey:key,CustomModel:model,Address:address,Rpm:rpm},
                $"expected saved mode {mode} with intact custom profile");
        }
        try
        {
            WithWindow(ui=>{
                ui.Mode.SelectedIndex=1;
                ui.Endpoint.Text=address;
                Check(Saved().Address==address,"address not saved");
                ui.Model.Text=model;
                Check(Saved().CustomModel==model,"model not saved");
                ui.Secret.Password=key;
                Check(Saved().CustomKey==key,"key not saved");
                ui.Rpm.Text=rpm;
                Check(Saved().Rpm==rpm,"RPM not saved");
                ui.Mode.SelectedIndex=0;
                CheckKeyless(ui,0);
                CheckSavedMode(Saved(),0);
                ui.Mode.SelectedIndex=1;
                CheckProfile(ui);
                CheckSavedMode(Saved(),2);
                ui.BatchZones.IsChecked=false;
                Check(!Saved().BatchZones,"batch toggle not saved");
                ui.StreamOutput.IsChecked=false;
                Check(!Saved().Streaming,"stream toggle not saved");
            });
            WithWindow(ui=>{
                CheckProfile(ui);
                Check(ui.BatchZones.IsChecked==false && ui.StreamOutput.IsChecked==false,"toggles not restored");
                ui.BatchZones.IsChecked=true;
                Check(Saved().BatchZones,"batch re-enable not saved");
                ui.StreamOutput.IsChecked=true;
                Check(Saved().Streaming,"stream re-enable not saved");
                ui.Mode.SelectedIndex=3;
                CheckKeyless(ui,3);
                CheckSavedMode(Saved(),9);
                // Preserve the Edge autosave before another mode change or Close can repair it.
                File.Copy(path,snapshot);
                ui.Mode.SelectedIndex=2;
                CheckKeyless(ui,2);
                CheckSavedMode(Saved(),3);
            });
            WithWindow(ui=>{
                CheckKeyless(ui,3);
                ui.Mode.SelectedIndex=1;
                CheckProfile(ui);
            },snapshot);
            WithWindow(ui=>{
                CheckKeyless(ui,2);
                ui.Mode.SelectedIndex=1;
                CheckProfile(ui);
                CheckSavedMode(Saved(),2);
            });
            for(int retired=4;retired<=8;retired++)
            {
                new LocalSettings{Mode=retired,Address=address,CustomKey=key,CustomModel=model,Rpm=rpm}.Save(snapshot);
                CheckSavedMode(LocalSettings.Load(snapshot),0);
                WithWindow(ui=>{
                    CheckKeyless(ui,0);
                    ui.Mode.SelectedIndex=1;
                    CheckProfile(ui);
                },snapshot);
            }
            WithWindow(ui=>{
                CheckProfile(ui);
                ui.Endpoint.Text=replacement;
                Check(ui.Secret.Password=="" && Saved() is {Address:replacement,CustomKey:""},"address change retained key");
            });
            WithWindow(ui=>{
                Check(ui.Mode.SelectedIndex==1 && ui.Endpoint.Text==replacement && ui.Secret.Password=="",
                    "old key returned after restart");
                ui.Mode.SelectedIndex=3;
                CheckKeyless(ui,3);
                ui.Mode.SelectedIndex=1;
                Check(ui.Endpoint.Text==replacement && ui.Secret.Password=="","Edge switch restored old custom key");
            });

            byte[] broken=[0x42,0x17,0x00,0xff];
            File.WriteAllBytes(path,broken);
            void CheckIntact()=>Check(File.ReadAllBytes(path).SequenceEqual(broken),"damaged settings overwritten");
            WithWindow(ui=>{
                ui.Mode.SelectedIndex=1;
                ui.Endpoint.Text=address;
                ui.Model.Text=model;
                ui.Secret.Password=key;
                ui.Rpm.Text=rpm;
                ui.StreamOutput.IsChecked=false;
                Drain();CheckIntact();
            });
            CheckIntact();
            Console.WriteLine("API autosave, profile switching, endpoint isolation and damaged settings protection PASS");
        }
        finally {temp.Delete(true);}
    }
}
