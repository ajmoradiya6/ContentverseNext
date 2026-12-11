const $ = id => document.getElementById(id);
const history = [];
let busy = false;
let selectedResult;
let pageNumber = 1;
const bytes = n => n < 1024 ? `${n} B` : n < 1048576 ? `${(n/1024).toFixed(1)} KiB` : `${(n/1048576).toFixed(2)} MiB`;
const duration = n => n < 1000 ? `${Math.round(n)} ms` : `${(n/1000).toFixed(2)} s`;
function setBusy(value) { busy=value; $('runDemo').disabled=value; $('files').disabled=value; $('clear').disabled=value; $('profile').disabled=value; }
async function status() {
  try { const r=await fetch('/api/status'); const s=await r.json();
    $('license').textContent=s.licensed ? 'Existing Syncfusion license loaded.' : 'No Syncfusion key found. Evaluation output may contain a watermark; do not treat size results as final.';
    $('cache').textContent=`Temporary PDFs in memory: ${bytes(s.storedBytes)} / ${s.retainedResults} results. Expires after 30 min; max 10 / 256 MiB.`;
  } catch { $('license').textContent='The local server is unavailable.'; }
}
function render() {
  $('empty').hidden=history.length>0; $('tableWrap').hidden=!history.length; $('export').disabled=!history.some(x=>!x.error);
  $('rows').replaceChildren();
  history.forEach(item=>{
    const tr=document.createElement('tr'); tr.className=item.error?'error-row':'result-row';
    const first=document.createElement('td');first.textContent=item.name;
    const sub=document.createElement('small');sub.textContent=item.profile;first.append(sub);tr.append(first);
    if(item.error){const td=document.createElement('td');td.colSpan=4;td.textContent=item.error;tr.append(td);}
    else {const change=(item.outputBytes/item.inputBytes-1)*100;
      [bytes(item.inputBytes),bytes(item.outputBytes),`${change>=0?'+':''}${change.toFixed(1)}%`,duration(item.conversionMs)].forEach((v,i)=>{const td=document.createElement('td');td.textContent=v;if(i===2)td.className=change>0?'positive':'negative';tr.append(td);});
      tr.tabIndex=0;tr.setAttribute('aria-label',`Preview ${item.name}, ${item.profile}`);tr.onclick=()=>select(item,tr);tr.onkeydown=e=>{if(e.key==='Enter')select(item,tr);};
    }$('rows').append(tr);
  });
}
function select(item,tr) {
  document.querySelectorAll('.selected').forEach(x=>x.classList.remove('selected'));if(tr)tr.classList.add('selected');
  $('detail').hidden=false; $('selectedName').textContent=`${item.name} / ${item.profile}`;
  $('originalSize').textContent=bytes(item.inputBytes);$('pdfSize').textContent=bytes(item.outputBytes);$('totalSize').textContent=bytes(item.combinedBytes);$('timing').textContent=`${item.pages} / ${duration(item.conversionMs)}`;
  $('notes').replaceChildren(); [...item.notes,`Browser round trip: ${duration(item.roundTripMs)}. Cache entries may expire; re-convert if a preview no longer loads.`].forEach(text=>{const li=document.createElement('li');li.textContent=text;$('notes').append(li);});
  $('preview').src=item.pdfUrl; $('download').href=item.pdfUrl; $('download').download=item.name.replace(/\.[^.]+$/,'')+'-'+item.profile+'.pdf';$('openPdf').href=item.pdfUrl;
}
async function convert(url,options,name,profile) {
  const started=performance.now();
  try {const response=await fetch(url,options);let item;
    try {item=await response.json();}catch{throw Error(`Server returned ${response.status}; the file may exceed the upload limit.`);}
    if(!response.ok)throw Error(item.error||'Conversion failed.');
    item.roundTripMs=performance.now()-started;history.unshift(item);render();select(item,$('rows').firstChild);$('progress').textContent=`Converted ${name}: ${item.pages} pages in ${duration(item.conversionMs)}.`;
  }catch(error){history.unshift({name,profile,error:error.message});render();$('progress').textContent=`Could not convert ${name}. See the result row.`;}await status();
}
async function upload(files) {if(busy||!files.length)return;setBusy(true);const profile=$('profile').value;
  try{for(const file of files){$('progress').textContent=`Converting ${file.name}...`;
    if(file.size>64*1024*1024){history.unshift({name:file.name,profile,error:'File exceeds 64 MiB.'});render();continue;}
    const form=new FormData();form.append('file',file);form.append('profile',profile);await convert('/api/convert',{method:'POST',body:form},file.name,profile);}}
  finally{setBusy(false);$('files').value='';}
}
$('files').onchange=e=>upload([...e.target.files]);
$('drop').ondragover=e=>{e.preventDefault();$('drop').classList.add('over');};$('drop').ondragleave=()=>$('drop').classList.remove('over');$('drop').ondrop=e=>{e.preventDefault();$('drop').classList.remove('over');upload([...e.dataTransfer.files]);};
$('runDemo').onclick=async()=>{if(busy)return;setBusy(true);const name=$('demo').value,profile=$('profile').value;$('progress').textContent='Converting demo...';try{await convert(`/api/demo/${name}?profile=${profile}`,{method:'POST'},`${name} demo`,profile);}finally{setBusy(false);}};
$('clear').onclick=async()=>{if(busy)return;try{const r=await fetch('/api/results',{method:'DELETE'});if(!r.ok)throw Error();history.length=0;render();$('detail').hidden=true;$('preview').src='about:blank';$('progress').textContent='Results and temporary PDFs cleared.';await status();}catch{$('progress').textContent='Could not clear the server cache.';}};
$('export').onclick=()=>{const fields=['name','profile','inputBytes','outputBytes','combinedBytes','pages','conversionMs','serverMs','roundTripMs'];const cell=v=>'"'+String(v??'').replace(/^([=+@-])/,'\t$1').replaceAll('"','""')+'"';const csv=[fields.join(','),...history.filter(x=>!x.error).map(x=>fields.map(f=>cell(x[f])).join(','))].join('\r\n');const url=URL.createObjectURL(new Blob([csv],{type:'text/csv'}));const a=document.createElement('a');a.href=url;a.download='conversion-results.csv';a.click();setTimeout(()=>URL.revokeObjectURL(url),1000);};
status();
