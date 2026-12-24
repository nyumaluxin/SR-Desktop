using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Automation;

internal sealed partial class Desktop {
    // One pending UIA invocation per phase. The Android main thread checks the
    // current provider and consumes the permit in StoreBridge.inc before input.
    internal sealed class StoreAutomation {
        readonly StoreOperation operation;
        readonly Process store;
        readonly IntPtr parent, window;
        int issued, previous=-1;
        internal StoreAutomation(StoreOperation op,Process process,IntPtr surface,IntPtr child) {
            operation=op; store=process; parent=surface; window=child;
            op.Arm(child);
        }

        bool Current() {
            return Owned(window,store) && GetWindow(parent,5)==window;
        }

        internal static string Detail(int phase,int code) {
            if(phase==0) {
                switch(code) {
                    case 0: return "no_snapshot";
                    case 32: return "no_provider";
                    case 33: return "multiple_providers";
                    case 34: return "window_unconfirmed";
                    case 35: return "covered";
                    case 36: return "welcome_stability";
                    case 37: return "no_download_group";
                    case 38: return "no_menu";
                    case 39: return "button_covered";
                    case 40: return "card_stability";
                }
            }
            if((phase==5 || phase<0) && code>=16 && code<=31 && (code&3)!=3)
                return "link="+((code&3)==0?"waiting":(code&3)==1?"matched":"closed")+
                       " original="+((code&8)!=0?"yes":"no")+" expired="+((code&4)!=0?"yes":"no");
            if(phase<0) {
                switch(code) {
                    case 1: return "window";
                    case 2: return "read_tree";
                    case 3: return "paused";
                    case 4: return "error";
                    case 5: return "welcome_shape";
                    case 6: return "card_shape";
                    case 7: return "live_tree";
                    case 8: return "target_changed";
                    case 9: return "share_dispatch";
                    case 10: return "invoke";
                    case 11: return "publish";
                }
            }
            return "unknown";
        }

        int Refuse(string cause) {
            DesktopLog.Event("store uia observer="+cause+" issued="+issued);
            return -1;
        }

        int lastDetail=-1;
        internal int Observe() {
            try {
                if(!Current()) return Refuse("window");
                int phase=operation.Phase;
                if(phase!=previous) {
                    DesktopLog.Event("store uia phase="+phase);
                    previous=phase;
                    lastDetail=-1;
                }
                if(phase==0 || phase==5 || phase<0) {
                    int code=operation.UiaDetail;
                    if(code!=lastDetail && (phase!=5 || code!=0))
                        DesktopLog.Event("store uia "+Detail(phase,code)+" issued="+issued);
                    lastDetail=code;
                }
                if(phase<0 || phase>12) return -1;
                var root=AutomationElement.FromHandle(window);
                var walker=TreeWalker.RawViewWalker;
                var first=walker.GetFirstChild(root);
                if((phase!=2 && phase!=4 && phase!=6 && phase!=10 && phase!=12) || phase==issued || first==null) return phase;
                long expected=operation.Node;
                var queue=new System.Collections.Generic.Queue<AutomationElement>();
                queue.Enqueue(root);
                AutomationElement target=null;
                int visited=0;
                while(queue.Count!=0) {
                    var element=queue.Dequeue();
                    if(++visited>1200) return Refuse("tree_limit");
                    var id=element.GetRuntimeId();
                    if(id!=null && id.Length>=2 && id[id.Length-2]==(int)(expected>>32) && id[id.Length-1]==(int)expected) {
                        var info=element.Current;
                        if(target!=null || info.ProcessId!=store.Id || info.FrameworkId!="Android" ||
                            !info.IsEnabled || info.IsOffscreen) return Refuse("target");
                        if(phase==4 && !String.Equals(info.Name.Trim(),"Поделиться",StringComparison.OrdinalIgnoreCase)) return Refuse("share_label");
                        target=element;
                    }
                    for(var child=walker.GetFirstChild(element);child!=null;child=walker.GetNextSibling(child)) {
                        if(queue.Count>=1200) return Refuse("queue_limit");
                        queue.Enqueue(child);
                    }
                }
                if(target==null) return phase; // Provider may still be publishing the new tree.
                var action=(InvokePattern)target.GetCurrentPattern(InvokePattern.Pattern);
                if(!Current() || !operation.Permit(phase,expected)) return Refuse("permit");
                issued=phase;
                action.Invoke();
                return phase;
            } catch(ElementNotAvailableException) {return Refuse("ElementNotAvailable");}
              catch(InvalidOperationException) {return Refuse("InvalidOperation");}
              catch(COMException) {return Refuse("COM");}
              catch(ArgumentException) {return Refuse("Argument");}
        }
    }
}
