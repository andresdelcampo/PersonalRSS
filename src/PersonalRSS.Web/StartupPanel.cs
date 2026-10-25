namespace PersonalRSS.Web;

internal static class StartupPanel
{
    public const string Html = """
<script>
const startupDetails=document.createElement('details');
startupDetails.innerHTML='<summary>Startup</summary><form id="startup-settings" style="display:grid;gap:.65rem"><label style="display:flex;align-items:center;gap:.45rem;font-size:.84rem"><input name="startAtSignIn" type="checkbox" style="width:auto" disabled> Start when I sign in</label><label style="display:flex;align-items:center;gap:.45rem;font-size:.84rem"><input name="restartOnFailure" type="checkbox" style="width:auto" disabled> Restart automatically if it exits</label><p id="startup-status" role="status" style="margin:0;color:#66767e;font-size:.78rem;line-height:1.4;overflow-wrap:anywhere">Open to check startup settings.</p><button type="submit" disabled>Save startup settings</button><p style="margin:0;color:#78868e;font-size:.75rem;line-height:1.4">Use Start-PersonalRSS.cmd to start the website and open it whenever you need it.</p></form>';
document.querySelector('.manage-body').append(startupDetails);
const startupForm=document.querySelector('#startup-settings'),startupStatus=document.querySelector('#startup-status');
let startupSupported=false,startupBusy=false;
function setStartupBusy(busy){startupBusy=busy;startupForm.setAttribute('aria-busy',String(busy));for(const control of startupForm.elements)control.disabled=busy||!startupSupported}
function renderStartup(data){startupSupported=data.supported;startupForm.elements.startAtSignIn.checked=data.startAtSignIn;startupForm.elements.restartOnFailure.checked=data.restartOnFailure;startupStatus.textContent=data.error||(data.installed?(data.supervising?'PersonalRSS is running with automatic supervision.':'Startup is installed; supervision is currently stopped.'):'Startup is not installed yet. Save to enable it.');if(data.lastEvent)startupStatus.textContent+=' '+data.lastEvent+(data.lastEventAt?' ('+new Date(data.lastEventAt).toLocaleString()+')':'');setStartupBusy(false)}
async function loadStartup(){setStartupBusy(true);startupStatus.textContent='Checking Windows startup settings…';try{const response=await fetch('/api/preferences/startup');if(!response.ok)throw new Error(await errorMessage(response,'Could not check startup settings.'));renderStartup(await response.json())}catch(error){startupSupported=false;startupStatus.textContent=error.message;setStartupBusy(false)}}
startupDetails.addEventListener('toggle',()=>{if(startupDetails.open&&!startupBusy)loadStartup()});
startupForm.onsubmit=async event=>{event.preventDefault();const settings={startAtSignIn:startupForm.elements.startAtSignIn.checked,restartOnFailure:startupForm.elements.restartOnFailure.checked};setStartupBusy(true);startupStatus.textContent='Saving Windows startup settings…';try{const response=await fetch('/api/preferences/startup',{method:'PUT',headers:{'content-type':'application/json','X-PersonalRSS-Startup':'1'},body:JSON.stringify(settings)});if(!response.ok)throw new Error(await errorMessage(response,'Could not save startup settings.'));renderStartup(await response.json());startupStatus.textContent='Startup settings saved. '+startupStatus.textContent}catch(error){await loadStartup();startupStatus.textContent=error.message+' '+startupStatus.textContent}finally{setStartupBusy(false)}};
</script>
""";
}
