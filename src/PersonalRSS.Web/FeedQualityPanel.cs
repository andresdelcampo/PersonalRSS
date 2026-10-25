namespace PersonalRSS.Web;

internal static class FeedQualityPanel
{
    public const string Html = """
<style>
#feed-quality{width:min(1120px,95vw);max-height:90vh;padding:1.3rem;border:1px solid #c7d5dc;border-radius:14px;color:#173247;background:#f9fbfc;box-shadow:0 20px 80px #17324740}#feed-quality::backdrop{background:#17324770}.quality-heading,.quality-controls{display:flex;align-items:center;flex-wrap:wrap;gap:1rem}.quality-heading{justify-content:space-between}.quality-heading h2{margin:0}.quality-heading button,.quality-controls button{border:0;border-radius:7px;padding:.5rem .8rem;background:#315f73;color:white;cursor:pointer}.quality-controls{margin:1rem 0}.quality-controls select{font:inherit;padding:.4rem;border:1px solid #b9c7cf;border-radius:6px}.quality-note{color:#60717d;font-size:.85rem;line-height:1.5}.quality-table-wrap{overflow:auto}.quality-table{width:100%;border-collapse:collapse;font-size:.9rem;font-variant-numeric:tabular-nums}.quality-table th,.quality-table td{text-align:right;padding:.7rem .5rem;border-bottom:1px solid #d8e2e7;white-space:nowrap}.quality-table th:first-child,.quality-table td:first-child{text-align:left;white-space:normal;min-width:160px}.quality-table th{color:#60717d;font-size:.78rem}.quality-table caption{text-align:left;padding-bottom:.6rem;color:#60717d}.quality-table a{color:#315f73}.quality-bar{display:flex;min-width:120px;height:9px;margin-top:.35rem;border-radius:5px;overflow:hidden;background:#e2e9ed}.quality-high{background:#397657}.quality-maybe{background:#a5b6c2}.quality-filtered{background:#b76258}.quality-legend{display:flex;flex-wrap:wrap;gap:1rem;font-size:.82rem}.quality-legend i{display:inline-block;width:.65rem;height:.65rem;border-radius:2px;margin-right:.3rem}#quality-open{margin:.35rem 0;width:100%;padding:.6rem;text-align:left;border:1px solid #d8e2e7;border-radius:8px;background:white;color:#315f73;font:650 .86rem system-ui;cursor:pointer}
</style>
<dialog id="feed-quality" aria-labelledby="quality-title">
<div class="quality-heading"><h2 id="quality-title">Feed quality</h2><button id="quality-close" type="button">Close</button></div>
<p class="quality-note">Compare the content each feed brings you. Uses current classifications, including your ratings, for both read and unread posts.</p>
<div class="quality-controls"><label>Received <select id="quality-days"><option value="30">Last 30 days</option><option value="90">Last 90 days</option><option value="0">All stored posts</option></select></label><label>Sort by <select id="quality-sort"><option value="highShare">Highest High %</option><option value="filteredShare">Highest Filtered %</option><option value="high">Most High posts</option><option value="total">Most posts</option><option value="name">Feed name</option></select></label><button id="quality-refresh" type="button">Update</button></div>
<div class="quality-legend"><span><i class="quality-high"></i>High · useful</span><span><i class="quality-maybe"></i>Maybe · uncertain</span><span><i class="quality-filtered"></i>Filtered · unwanted</span></div>
<p id="quality-status" class="quality-note" role="status" aria-live="polite"></p>
<div class="quality-table-wrap"><table class="quality-table"><caption>High % = High / all posts received in the period. Small samples and many Maybe posts need more evidence.</caption><thead><tr><th scope="col">Feed / content mix</th><th scope="col">Total</th><th scope="col">High</th><th scope="col">Maybe</th><th scope="col">Filtered</th><th scope="col">High %</th><th scope="col">Filtered %</th><th scope="col">You rated</th><th scope="col">Last post date</th></tr></thead><tbody id="quality-rows"></tbody></table></div>
<p class="quality-note">Periods use when posts were first received, rather than publication dates. Last post date is the latest publication date among all stored posts, regardless of the selected period. Classifications can change as the reader learns. To unsubscribe after reviewing, use Manage → Remove a feed.</p>
</dialog>
<script>
(()=>{
const dialog=document.querySelector('#feed-quality'),rows=document.querySelector('#quality-rows'),status=document.querySelector('#quality-status'),days=document.querySelector('#quality-days'),sort=document.querySelector('#quality-sort'),update=document.querySelector('#quality-refresh');
const open=document.createElement('button');open.id='quality-open';open.type='button';open.textContent='Feed quality';document.querySelector('.manage-body').prepend(open);
let data=[],request=0;
function render(){
 const metric=f=>sort.value==='filteredShare'?(f.total?f.filtered/f.total:-1):sort.value==='highShare'?(f.highShare??-1):f[sort.value];
 const sorted=[...data].sort((a,b)=>sort.value==='name'?a.name.localeCompare(b.name):(metric(b)-metric(a)||a.name.localeCompare(b.name)));
 rows.replaceChildren();
 for(const feed of sorted){
  const row=document.createElement('tr'),name=document.createElement('td'),link=document.createElement('a');link.textContent=feed.name;link.href=`/?feed=${encodeURIComponent(feed.slug)}`;
  link.onclick=event=>{event.preventDefault();dialog.close();document.querySelector('.manage').open=false;selectFeed(feed,true)};name.append(link);
  const bar=document.createElement('div');bar.className='quality-bar';bar.setAttribute('aria-hidden','true');
  for(const band of ['high','maybe','filtered']){const segment=document.createElement('span');segment.className=`quality-${band}`;segment.style.width=`${feed.total?100*feed[band]/feed.total:0}%`;bar.append(segment)}
  name.append(bar);row.append(name);
  for(const value of [feed.total,feed.high,feed.maybe,feed.filtered,feed.highShare===null?'—':`${(100*feed.highShare).toFixed(1)}%`,feed.total?(100*feed.filtered/feed.total).toFixed(1)+'%':'—',feed.rated,feed.lastPostDate?new Date(feed.lastPostDate).toLocaleDateString():'No stored posts']){const cell=document.createElement('td');cell.textContent=String(value);row.append(cell)}rows.append(row);
 }
}
async function load(){
 const current=++request;data=[];rows.replaceChildren();status.textContent='Loading feed quality…';update.disabled=true;
 try{const response=await fetch(`/api/feeds/quality?days=${days.value}`,{cache:'no-store'});if(!response.ok)throw new Error('Could not load feed quality. Use Update to try again.');const result=await response.json();if(current!==request)return;data=result;render();const total=data.reduce((n,f)=>n+f.total,0);status.textContent=data.length?`${data.length} feeds · ${total.toLocaleString()} posts${total?'':'. No posts received in this period; try a longer period.'}`:'No feeds yet. Add a feed under Manage.'}
 catch(error){if(current===request)status.textContent=error.message}finally{if(current===request)update.disabled=false}
}
open.onclick=()=>{dialog.showModal();load()};document.querySelector('#quality-close').onclick=()=>dialog.close();days.onchange=load;sort.onchange=render;update.onclick=load;
})();
</script>
""";
}

