namespace PersonalRSS.Web;

internal static class CorrectionReview
{
    public const string Html = """
<style>
#correction-review{box-sizing:border-box;width:min(34rem,94vw);max-height:88vh;overflow:auto;border:1px solid #bfced5;border-radius:12px;padding:1.25rem;color:#173247;background:white}
#correction-review::backdrop{background:#17324760}
#correction-review h2{font-size:1.2rem;margin:0}
#correction-review form{display:grid;gap:.85rem}
#correction-review p{margin:0;line-height:1.45}
#correction-review label{display:grid;gap:.3rem;font-weight:600}
#correction-review select,#correction-review textarea{font:inherit;border:1px solid #a9bac3;border-radius:6px;padding:.45rem;max-width:100%}
#correction-review button{font:inherit;cursor:pointer;border:0;border-radius:6px;background:#315f73;color:white;padding:.45rem .75rem}
#correction-review button.secondary{color:#254a5b;background:#e8eef1}
#correction-review .review-actions{display:flex;flex-wrap:wrap;gap:.4rem}
#correction-explanation{white-space:pre-line}
</style>
<dialog id="correction-review" aria-labelledby="correction-heading"><form>
<h2 id="correction-heading"></h2><p id="correction-title"></p><p id="correction-explanation"></p>
<details><summary>Prediction details</summary><p id="correction-confidence"></p></details>
<label>What did the filter miss?<select name="category"><option value="">Choose a reason (optional)</option>
<option>Offers and discounts</option><option>Topic rule too broad</option><option>Important topic or words</option>
<option>Misleading similarity to past votes</option><option>Other</option></select></label>
<label>Your explanation (optional)<textarea name="note" maxlength="2000" rows="3"></textarea></label>
<p id="correction-message" role="status"></p>
<div class="review-actions"><button type="submit" value="done">Done</button>
<button class="secondary" type="submit" value="avoided">Review avoided topics</button>
<button class="secondary" type="submit" value="preferred">Review always-included topics</button></div>
</form></dialog>
<script>
const correctionDialog=document.querySelector('#correction-review');
const correctionForm=correctionDialog.querySelector('form');
let currentCorrection=null, savingCorrection=false;
function showCorrection(correction){
    currentCorrection=correction;
    const positive=correction.vote>0;
    document.querySelector('#correction-heading').textContent=positive?'Why was this article filtered?':'Why was this article ranked High?';
    document.querySelector('#correction-title').textContent=correction.title;
    const reason=correction.automaticReason||'The scorer did not record an explanation for this prediction.';
    // Explicit rules take precedence over the model evidence appended to the stored explanation.
    const rule=reason.match(/^Matched your explicit (avoided|always-included) topic “(.+?)”\./s);
    let explanation=reason;
    if(rule)explanation='The article matched “'+rule[2]+'” in your '+(rule[1]==='avoided'?'avoided':'always-included')+' topics. That rule put it in '+correction.predictedBand+'.';
    else if(reason.includes('Calibrated combined model:'))explanation='Based on the words in this article and stories you previously rated, the model expected you to '+(positive?'skip':'read')+' it. Open Prediction details to see the evidence it used.';
    document.querySelector('#correction-explanation').textContent=explanation;
    document.querySelector('#correction-confidence').textContent=[
        'Automatic relevance '+correction.automaticScore.toFixed(2)+' · confidence '+correction.automaticConfidence.toFixed(2),
        explanation===reason?null:reason,
        correction.confidenceReason
    ].filter(Boolean).join('. ');
    correctionForm.querySelector('details').open=false;
    correctionForm.elements.category.value=correction.category||'';
    correctionForm.elements.note.value=correction.note||'';
    correctionForm.elements.note.placeholder=positive?'Which words or details made this worth reading?':'What gave this away as an ad or made it irrelevant?';
    document.querySelector('#correction-message').textContent=correction.withdrawnAt?'You later changed or removed this vote.':'Your vote and the original prediction have been saved.';
    correctionDialog.showModal();
}
correctionDialog.oncancel=event=>{if(savingCorrection)event.preventDefault()};
correctionForm.onsubmit=async event=>{
    event.preventDefault();
    if(savingCorrection)return;
    const action=event.submitter?.value||'done', category=correctionForm.elements.category.value||null;
    const note=correctionForm.elements.note.value.trim()||null;
    if(category!==currentCorrection.category||note!==currentCorrection.note){
        savingCorrection=true;
        try{
            const response=await fetch('/api/corrections/'+currentCorrection.id,{method:'PUT',
                headers:{'content-type':'application/json'},body:JSON.stringify({category,note})});
            if(!response.ok)throw new Error();
            currentCorrection.category=category;
            currentCorrection.note=note;
        }catch{
            document.querySelector('#correction-message').textContent='Your vote is saved. Your explanation could not be saved. Try again.';
            return;
        }finally{savingCorrection=false}
    }
    correctionDialog.close();
    if(action==='avoided'||action==='preferred')openCorrectionTopics(action);
};
</script>
""";

    public const string History = """
<script>
const correctionHistory=document.createElement('details');
correctionHistory.innerHTML='<summary>Filter corrections</summary><p><a download="personalrss-corrections.json" href="/api/corrections">Export all corrections (JSON)</a></p><ul aria-label="Latest 25 corrections"></ul>';
document.querySelector('.manage-body').append(correctionHistory);
correctionHistory.ontoggle=async()=>{
    if(!correctionHistory.open)return;
    const list=correctionHistory.querySelector('ul');
    list.textContent='Loading corrections…';
    try{
        const response=await fetch('/api/corrections?limit=25');
        if(!response.ok)throw new Error();
        const corrections=await response.json();
        list.replaceChildren();
        if(!corrections.length)list.textContent='No corrections recorded yet.';
        for(const correction of corrections){
            const item=document.createElement('li'),button=document.createElement('button');
            button.type='button';
            button.textContent=correction.predictedBand+' → '+(correction.vote>0?'Interested':'Not interested')+' · '+correction.title+(correction.withdrawnAt?' (withdrawn)':'');
            button.onclick=()=>showCorrection(correction);
            item.append(button);list.append(item);
        }
    }catch{list.textContent='Could not load corrections. Reopen this section to retry.'}
};
function openCorrectionTopics(section){
    document.querySelector('.manage').open=true;
    const topics=section==='preferred'?preferredTopicDetails:avoidedTopicDetails;
    topics.open=true;
    topics.querySelector('summary').focus();
    topics.scrollIntoView({block:'nearest'});
}
</script>
""";
}
