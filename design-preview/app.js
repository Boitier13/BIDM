const $ = (selector, root = document) => root.querySelector(selector);
const $$ = (selector, root = document) => [...root.querySelectorAll(selector)];
const clone = (value) => JSON.parse(JSON.stringify(value));
const initialItems = [
  {id:'d1',name:'Archive_Projet_Creatif_2026.zip',source:'cdn.exemple.net · HTTP',size:1421654016,progress:1,status:'paused',speed:'—',eta:'—',kind:'package'},
  {id:'d2',name:'Sauvegarde_photos_voyage.tar',source:'stockage.exemple.fr · HTTPS',size:62495130,progress:27,status:'paused',speed:'—',eta:'—',kind:'package'},
  {id:'d3',name:'ملفات_الدراسة_الجزء_الثالث.pdf',source:'documents.exemple.org · HTTPS',size:793034752,progress:2,status:'paused',speed:'—',eta:'—',kind:'doc'},
  {id:'d4',name:'Cours_de_montage — Session_04.mp4',source:'media.exemple.net · HTTPS',size:0,progress:0,status:'paused',speed:'—',eta:'—',kind:'video'},
  {id:'d5',name:'inventaire-maison.csv',source:'ftp.exemple.fr · FTP',size:4823012,progress:0,status:'waiting',speed:'—',eta:'—',kind:'doc'},
  {id:'d6',name:'Album_famille_2025.flac',source:'musique.exemple.net · SFTP',size:353370112,progress:2,status:'paused',speed:'—',eta:'—',kind:'music'},
  {id:'d7',name:'Mise_a_jour_logiciel_4.2.1.metalink',source:'sources.exemple.org · Metalink',size:0,progress:0,status:'error',speed:'—',eta:'—',kind:'package',error:'La source ne répond pas. Réessayez ou vérifiez votre connexion.'},
  {id:'d8',name:'Guide_de_demarrage.pdf',source:'documentation.exemple.org · HTTPS',size:18432000,progress:100,status:'complete',speed:'—',eta:'—',kind:'doc'}
];
let items = clone(initialItems);
let activeFilter = 'all';
let activeSort = 'order';
let activeMode = 'url';
let queueLimit = 3;
let selectedFile = null;
let detailId = null;
let rowOrder = items.map(x => x.id);
let idSequence = 20;

const statusText = {active:'En cours',waiting:'En attente',paused:'En pause',complete:'Terminé',error:'Erreur'};
const statusFilterNames = {all:'Tout',active:'Actifs',waiting:'En attente',paused:'En pause',complete:'Terminés',error:'Erreurs'};
const icons = {package:'i-package',video:'i-video',music:'i-music',doc:'i-file'};
const bytes = (n) => {if(!n)return 'Inconnue';const units=['o','Ko','Mo','Go','To'];let i=0,v=n;while(v>=1024&&i<units.length-1){v/=1024;i++}return `${v.toLocaleString('fr-FR',{maximumFractionDigits:i?1:0})} ${units[i]}`};
const icon = (name) => `<svg class="icon" aria-hidden="true"><use href="#${name}"/></svg>`;
const safe = (s) => String(s).replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
function getVisible(){
  let result=items.filter(item=>activeFilter==='all'||item.status===activeFilter);
  const query=$('#search').value.trim().toLocaleLowerCase('fr');
  if(query) result=result.filter(item=>(item.name+' '+item.source).toLocaleLowerCase('fr').includes(query));
  if(activeSort==='name') result.sort((a,b)=>a.name.localeCompare(b.name,'fr'));
  if(activeSort==='size') result.sort((a,b)=>b.size-a.size);
  if(activeSort==='progress') result.sort((a,b)=>b.progress-a.progress);
  if(activeSort==='order') result.sort((a,b)=>rowOrder.indexOf(a.id)-rowOrder.indexOf(b.id));
  return result;
}
function render(){
  const counts={all:items.length,active:0,waiting:0,paused:0,complete:0,error:0};
  items.forEach(i=>counts[i.status]=(counts[i.status]||0)+1);
  $('#active-count').textContent=counts.active;
  $('#paused-count').textContent=counts.paused;
  $('#done-count').textContent=counts.complete;
  $('#all-count').textContent=counts.all;
  $('#filter-active').textContent=counts.active;
  $('#filter-waiting').textContent=counts.waiting;
  $('#filter-paused').textContent=counts.paused;
  $('#filter-complete').textContent=counts.complete;
  $('#filter-error').textContent=counts.error;
  const visible=getVisible();
  $('#download-list').innerHTML=visible.map(rowTemplate).join('');
  const isEmpty=visible.length===0;
  $('#empty-state').classList.toggle('hidden',!isEmpty);
  $('#download-list').classList.toggle('hidden',isEmpty);
  $('#table-wrap').classList.toggle('empty-mode',isEmpty);
  $('#footer-count').textContent=`${visible.length} ${visible.length===1?'élément':'éléments'} affiché${visible.length===1?'':'s'}`;
  $('#clear-search').classList.toggle('hidden',!$('#search').value);
  renderQueue();
  if(detailId) updateDetails(items.find(x=>x.id===detailId));
}
function rowTemplate(item){
  const label=statusText[item.status]||item.status;
  const playAction=item.status==='active'?'pause':'resume';
  const playIcon=item.status==='active'?'i-pause':'i-play';
  const primaryTitle=item.status==='active'?'Mettre en pause':item.status==='complete'?'Ouvrir le fichier':item.status==='error'?'Réessayer':'Reprendre';
  return `<article class="download-row" role="listitem" data-id="${safe(item.id)}" tabindex="0" aria-label="${safe(item.name)}, ${label}">
    <div class="file-name"><span class="file-type ${safe(item.kind)}">${icon(icons[item.kind]||'i-file')}</span><div class="name-copy"><div class="name-title" title="${safe(item.name)}">${safe(item.name)}</div><div class="name-sub">${safe(item.source)}</div></div></div>
    <span class="size-cell">${bytes(item.size)}</span>
    <div class="progress-cell"><div class="progress-track"><i style="width:${Math.max(0,Math.min(100,item.progress))}%"></i></div><span class="progress-percent">${item.progress}%</span></div>
    <span class="speed-cell">${safe(item.speed||'—')}</span><span class="eta-cell">${safe(item.eta||'—')}</span>
    <span class="status-pill ${safe(item.status)}">${label}</span>
    <div class="row-actions">
      <button class="row-action primary-action" data-row-action="${playAction}" title="${primaryTitle}" aria-label="${primaryTitle}">${icon(playIcon)}</button>
      <button class="row-action ${item.limited?'limited':''}" data-row-action="limit" title="${item.limited?'Retirer la limite':'Définir une limite'}" aria-label="${item.limited?'Retirer la limite':'Définir une limite'}">${icon('i-gauge')}</button>
      <button class="row-action" data-row-action="details" title="Détails" aria-label="Détails">${icon('i-file')}</button>
      <button class="row-action" data-row-action="folder" title="Ouvrir le dossier" aria-label="Ouvrir le dossier">${icon('i-folder')}</button>
      <button class="row-action danger" data-row-action="remove" title="Retirer de BDM" aria-label="Retirer de BDM">${icon('i-trash')}</button>
    </div>
  </article>`;
}
function renderQueue(){
  const queued=items.filter(x=>x.status==='waiting'||x.status==='paused').sort((a,b)=>rowOrder.indexOf(a.id)-rowOrder.indexOf(b.id));
  $('#queue-count').textContent=queued.length;
  $('#queue-list').innerHTML=queued.map((item,index)=>`<div class="queue-item" draggable="true" data-queue-id="${safe(item.id)}"><span class="drag-grip" aria-hidden="true">⠿</span><span class="file-type ${safe(item.kind)}">${icon(icons[item.kind]||'i-file')}</span><div class="queue-copy"><strong>${safe(item.name)}</strong><small>${safe(item.status==='waiting'?'Prêt à démarrer':'En pause')} · ${bytes(item.size)}</small></div><button class="row-action" data-queue-action="up" aria-label="Monter dans la file" ${index===0?'disabled':''}>↑</button><button class="row-action" data-queue-action="down" aria-label="Descendre dans la file" ${index===queued.length-1?'disabled':''}>↓</button></div>`).join('');
  $('#queue-empty').classList.toggle('hidden',queued.length>0);
  $('#queue-limit').textContent=queueLimit;
}
function setFilter(filter){activeFilter=filter;$$('.filter-tab').forEach(t=>{const on=t.dataset.filter===filter;t.classList.toggle('active',on);t.setAttribute('aria-selected',String(on))});render()}
function toast(message,kind='success'){
  const box=$('#toast-stack');const el=document.createElement('div');el.className=`toast ${kind==='warn'?'warn':''}`;el.innerHTML=`${icon(kind==='warn'?'i-xcircle':'i-check')}<span>${safe(message)}</span>`;box.append(el);setTimeout(()=>el.remove(),3100)
}
function updateDetails(item){if(!item){closeDetails();return}detailId=item.id;$('#detail-name').textContent=item.name;$('#detail-percent').textContent=`${item.progress}%`;$('#detail-status').textContent=statusText[item.status]||item.status;$('#detail-progress-bar').style.width=`${item.progress}%`;$('#detail-size').textContent=bytes(item.size);$('#detail-speed').textContent=item.speed||'—';$('#detail-eta').textContent=item.eta||'—';$('#detail-protocol').textContent=item.source.split('·').pop().trim();$('#detail-path').textContent=$('#destination').value||'Téléchargements';$('#details-panel').classList.remove('hidden')}
function closeDetails(){detailId=null;$('#details-panel').classList.add('hidden')}
function openDialog(mode='url'){
  activeMode=mode;selectedFile=null;$('#selected-file').classList.add('hidden');$('#file-picker-state').classList.toggle('hidden',mode!=='file');$('#dialog-body').classList.toggle('hidden',mode==='file');$('#dialog-tabs').classList.remove('hidden');
  $$('.dialog-tab').forEach(t=>t.classList.toggle('selected',t.dataset.mode===mode));
  $('#dialog-title').textContent=mode==='file'?'Ajouter un fichier torrent ou Metalink':'Ajouter un téléchargement';$('#dialog-subtitle').textContent=mode==='file'?'Importez un fichier .torrent ou Metalink.':'Collez le lien du fichier à télécharger.';
  $('#submit-add span').textContent=mode==='file'?'Ajouter à la file':'Ajouter à la file';$('#dialog-error').classList.add('hidden');$('#url-input').value='';$('#modal-backdrop').classList.remove('hidden');setTimeout(()=>mode==='url'?$('#url-input').focus():$('#choose-file').focus(),30)
}
function closeDialog(){$('#modal-backdrop').classList.add('hidden')}
function confirmDialog(title,copy,confirmText='Confirmer'){
  return new Promise(resolve=>{
    const layer=document.createElement('div');layer.className='modal-backdrop';layer.innerHTML=`<section class="dialog confirm-dialog" role="alertdialog" aria-modal="true"><header class="dialog-head"><div><span class="dialog-icon">${icon('i-trash')}</span><div><h2>${safe(title)}</h2><p>${safe(copy)}</p></div></div><button class="icon-button" data-no aria-label="Annuler">${icon('i-close')}</button></header><footer class="dialog-actions"><button class="text-button" data-no>Annuler</button><button class="command primary" data-yes>${safe(confirmText)}</button></footer></section>`;
    document.body.append(layer);const finish=value=>{layer.remove();resolve(value)};layer.querySelectorAll('[data-no]').forEach(b=>b.addEventListener('click',()=>finish(false)));layer.querySelector('[data-yes]').addEventListener('click',()=>finish(true));layer.addEventListener('click',e=>{if(e.target===layer)finish(false)});layer.querySelector('[data-no]').focus();
  })
}
function validDemoUrl(raw){
  try{const url=new URL(raw);return ['http:','https:','ftp:','sftp:','magnet:'].includes(url.protocol)}catch{return false}
}
async function handleAdd(event){
  event.preventDefault();const error=$('#dialog-error');error.classList.add('hidden');let additions=[];
  if(activeMode==='file'){
    if(!selectedFile){error.textContent='Choisissez un fichier .torrent ou Metalink avant de continuer.';error.classList.remove('hidden');return}
    const name=selectedFile.name;const kind=/\.torrent$/i.test(name)?'package':'doc';additions.push({name,source:/\.torrent$/i.test(name)?'BitTorrent · fichier local':'Metalink · fichier local',size:selectedFile.size,progress:0,status:'waiting',speed:'—',eta:'—',kind});
  }else{
    const urls=$('#url-input').value.split(/\n+/).map(s=>s.trim()).filter(Boolean);
    if(!urls.length){error.textContent='Saisissez au moins une adresse de téléchargement.';error.classList.remove('hidden');return}
    const invalid=urls.find(url=>!validDemoUrl(url));if(invalid){error.textContent='Adresse non reconnue. Utilisez HTTP, HTTPS, FTP, SFTP ou un lien magnet.';error.classList.remove('hidden');return}
    additions=urls.map(raw=>{let parsed;try{parsed=new URL(raw)}catch{};let source=(parsed?.hostname||'Lien magnet')+' · '+(parsed?.protocol||'').replace(':','').toUpperCase();const last=(parsed?.pathname||'').split('/').filter(Boolean).pop();return {name:last?decodeURIComponent(last):'Nouveau téléchargement',source,size:0,progress:0,status:$('#start-mode').value==='paused'?'paused':'waiting',speed:'—',eta:'—',kind:/\.(mp4|mkv|mov)$/i.test(last||'')?'video':/\.(mp3|flac|wav)$/i.test(last||'')?'music':'package'}})
  }
  additions.forEach(item=>{item.id='new-'+(idSequence++);items.unshift(item);rowOrder.unshift(item.id)});setFilter('all');closeDialog();toast(`${additions.length} téléchargement${additions.length>1?'s':''} ajouté${additions.length>1?'s':''} à la maquette.`,'warn');
}
function setView(view){const pages={home:'#home-view',queue:'#queue-view',settings:'#settings-view'};Object.entries(pages).forEach(([key,selector])=>$(selector).classList.toggle('hidden',key!==view));$$('[data-nav]').forEach(b=>{const selected=b.dataset.nav===view;b.classList.toggle('selected',selected);if(selected)b.setAttribute('aria-current','page');else b.removeAttribute('aria-current')});if(view==='queue')renderQueue()}
function moveQueue(id,direction){const queued=items.filter(x=>x.status==='waiting'||x.status==='paused').sort((a,b)=>rowOrder.indexOf(a.id)-rowOrder.indexOf(b.id));const i=queued.findIndex(x=>x.id===id);const target=i+direction;if(i<0||target<0||target>=queued.length)return;const a=queued[i].id,b=queued[target].id;const ia=rowOrder.indexOf(a),ib=rowOrder.indexOf(b);[rowOrder[ia],rowOrder[ib]]=[rowOrder[ib],rowOrder[ia]];renderQueue();toast('Ordre de la file mis à jour.','warn')}

$('#download-list').addEventListener('click',async e=>{
  const row=e.target.closest('.download-row');if(!row)return;const item=items.find(x=>x.id===row.dataset.id);if(!item)return;const action=e.target.closest('[data-row-action]')?.dataset.rowAction;
  if(!action){updateDetails(item);return}
  if(action==='details'){updateDetails(item);return}
  if(action==='pause'||action==='resume'){
    if(item.status==='complete'){toast('Dans l’application, ce bouton ouvrira le fichier terminé.','warn');return}
    if(item.status==='error'){item.status='waiting';toast('Téléchargement replacé dans la file de la maquette.','warn')}
    else if(item.status==='active'){item.status='paused';item.speed='—';item.eta='—';toast('Téléchargement mis en pause.','warn')}
    else {item.status='active';item.speed='2,4 Mo/s';item.eta='00:42:18';toast('Téléchargement repris dans la maquette.','warn')}
    render();return
  }
  if(action==='limit'){item.limited=!item.limited;render();toast(item.limited?'Limite de débit activée dans la maquette.':'Limite de débit retirée dans la maquette.','warn');return}
  if(action==='folder'){toast('L’ouverture du dossier sera reliée à Windows dans l’application.','warn');return}
  if(action==='remove'){
    const remove=await confirmDialog('Retirer ce téléchargement ?',item.status==='active'?'Le transfert sera arrêté. Son fichier partiel sera conservé.':'Le résultat sera retiré de BDM ; le fichier local ne sera pas supprimé.','Retirer');
    if(remove){items=items.filter(x=>x.id!==item.id);rowOrder=rowOrder.filter(x=>x!==item.id);if(detailId===item.id)closeDetails();render();toast('Téléchargement retiré de la maquette.','warn')}
  }
});
$('#download-list').addEventListener('keydown',e=>{if((e.key==='Enter'||e.key===' ')&&e.target.classList.contains('download-row')){e.preventDefault();const item=items.find(x=>x.id===e.target.dataset.id);if(item)updateDetails(item)}});
$$('.filter-tab').forEach(tab=>tab.addEventListener('click',()=>setFilter(tab.dataset.filter)));
$('#search').addEventListener('input',render);
$('#clear-search').addEventListener('click',()=>{$('#search').value='';render();$('#search').focus()});
$('#sort').addEventListener('change',e=>{activeSort=e.target.value;render()});
$$('[data-action="add"]').forEach(b=>b.addEventListener('click',()=>openDialog('url')));
$$('[data-action="torrent"]').forEach(b=>b.addEventListener('click',()=>openDialog('file')));
$$('[data-nav]').forEach(b=>b.addEventListener('click',()=>setView(b.dataset.nav)));
$$('[data-action="close-dialog"]').forEach(b=>b.addEventListener('click',closeDialog));
$('#modal-backdrop').addEventListener('click',e=>{if(e.target===$('#modal-backdrop'))closeDialog()});
$$('.dialog-tab').forEach(b=>b.addEventListener('click',()=>{activeMode=b.dataset.mode;$('#file-picker-state').classList.toggle('hidden',activeMode!=='file');$('#dialog-body').classList.toggle('hidden',activeMode==='file');$$('.dialog-tab').forEach(t=>t.classList.toggle('selected',t===b));$('#dialog-title').textContent=activeMode==='file'?'Ajouter un fichier torrent ou Metalink':'Ajouter un téléchargement';$('#dialog-subtitle').textContent=activeMode==='file'?'Importez un fichier .torrent ou Metalink.':'Collez le lien du fichier à télécharger.'}));
$('#add-form').addEventListener('submit',handleAdd);
$('#choose-file').addEventListener('click',()=>$('#file-input').click());
$('#browse-button').addEventListener('click',()=>toast('Le sélecteur de dossier Windows sera disponible dans l’application native.','warn'));
$('#file-input').addEventListener('change',e=>{selectedFile=e.target.files[0]||null;if(selectedFile){$('#selected-file-name').textContent=selectedFile.name;$('#selected-file').classList.remove('hidden')}});
$('#remove-file').addEventListener('click',()=>{selectedFile=null;$('#file-input').value='';$('#selected-file').classList.add('hidden')});
$('#dropzone').addEventListener('dragover',e=>{e.preventDefault();e.currentTarget.classList.add('drag-over')});
$('#dropzone').addEventListener('dragleave',e=>e.currentTarget.classList.remove('drag-over'));
$('#dropzone').addEventListener('drop',e=>{e.preventDefault();e.currentTarget.classList.remove('drag-over');const f=e.dataTransfer.files[0];if(f){selectedFile=f;$('#selected-file-name').textContent=f.name;$('#selected-file').classList.remove('hidden')}});
$$('[data-action="pause-all"]').forEach(b=>b.addEventListener('click',()=>{let changed=0;items.forEach(x=>{if(x.status==='active'){x.status='paused';x.speed='—';x.eta='—';changed++}});render();toast(changed?`${changed} téléchargement${changed>1?'s':''} mis en pause.`:'Aucun téléchargement actif à mettre en pause.',changed?'warn':'success')}));
$$('[data-action="clean-menu"]').forEach(b=>b.addEventListener('click',()=>$('#clean-menu').classList.toggle('hidden')));
document.addEventListener('click',e=>{if(!e.target.closest('.clean-menu-wrap'))$('#clean-menu').classList.add('hidden')});
async function cleanStatuses(statuses,label){const count=items.filter(x=>statuses.includes(x.status)).length;if(!count){toast(`Aucun téléchargement ${label.toLowerCase()} à retirer.`);return}const ok=await confirmDialog(`Retirer ${label.toLowerCase()} ?`,`${count} élément${count>1?'s':''} seront retirés de la liste. Les fichiers téléchargés ne seront pas supprimés.`,'Retirer');if(ok){items=items.filter(x=>!statuses.includes(x.status));rowOrder=items.map(x=>x.id);render();toast(`${count} élément${count>1?'s':''} retiré${count>1?'s':''} de la maquette.`,'warn')}}
$$('[data-action="clear-completed"]').forEach(b=>b.addEventListener('click',()=>cleanStatuses(['complete'],'les téléchargements terminés')));
$$('[data-action="clear-errors"]').forEach(b=>b.addEventListener('click',()=>cleanStatuses(['error'],'les erreurs')));
$$('[data-action="clear-results"]').forEach(b=>b.addEventListener('click',()=>cleanStatuses(['complete','error'],'les résultats')));
$('#settings-browse').addEventListener('click',()=>toast('Le sélecteur de dossier Windows sera relié dans l’application native.','warn'));
['startup-setting','close-setting','settings-destination','settings-speed'].forEach(id=>{$('#'+id).addEventListener('change',()=>toast('Préférence modifiée pour cette maquette — elle n’est pas encore persistée.','warn'))});
$('#theme-toggle').addEventListener('click',()=>{document.body.classList.toggle('dark');const dark=document.body.classList.contains('dark');$('#theme-toggle').innerHTML=`${icon(dark?'i-moon':'i-sun')}<span>${dark?'Sombre':'Clair'}</span>`;toast(`Thème ${dark?'sombre':'clair'} activé.`,'warn')});
$('#queue-minus').addEventListener('click',()=>{queueLimit=Math.max(1,queueLimit-1);renderQueue()});$('#queue-plus').addEventListener('click',()=>{queueLimit=Math.min(20,queueLimit+1);renderQueue()});
$('#queue-list').addEventListener('click',e=>{const row=e.target.closest('.queue-item');const action=e.target.closest('[data-queue-action]')?.dataset.queueAction;if(row&&action)moveQueue(row.dataset.queueId,action==='up'?-1:1)});
$('#queue-list').addEventListener('dragstart',e=>{const row=e.target.closest('.queue-item');if(row){e.dataTransfer.setData('text/plain',row.dataset.queueId);e.dataTransfer.effectAllowed='move'}});
$('#queue-list').addEventListener('dragover',e=>{if(e.target.closest('.queue-item')){e.preventDefault();e.dataTransfer.dropEffect='move'}});
$('#queue-list').addEventListener('drop',e=>{e.preventDefault();const target=e.target.closest('.queue-item');const from=e.dataTransfer.getData('text/plain');if(!target||!from||target.dataset.queueId===from)return;const fromIndex=rowOrder.indexOf(from),toIndex=rowOrder.indexOf(target.dataset.queueId);rowOrder.splice(fromIndex,1);rowOrder.splice(toIndex,0,from);renderQueue();toast('Ordre de la file mis à jour.','warn')});
$$('[data-action="close-details"]').forEach(b=>b.addEventListener('click',closeDetails));
document.addEventListener('keydown',e=>{if((e.metaKey||e.ctrlKey)&&e.key.toLowerCase()==='k'){e.preventDefault();setView('home');$('#search').focus()}if(e.key==='Escape'){if(!$('#modal-backdrop').classList.contains('hidden'))closeDialog();else closeDetails()}});
render();
