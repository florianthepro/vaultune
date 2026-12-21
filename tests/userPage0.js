
 (function(){
  const root=document.querySelector('#VaultuneUserPage');
  const notice=root.querySelector('#vuNotice');
  const el=id=>root.querySelector('#'+id);
  const msg=text=>{notice.textContent=text;};
  let importReady=false;
  async function api(path,method='GET',data){
   const opts={type:method,url:ApiClient.getUrl('Vaultune/'+path),dataType:'json'};
   if(data){opts.contentType='application/json';opts.data=JSON.stringify(data);}
   return ApiClient.ajax(opts);
  }
  function row(container,title,actions){
   const div=document.createElement('div');div.style.cssText='padding:1rem 0;border-bottom:1px solid var(--theme-text-color,#888)';
   const strong=document.createElement('strong');strong.textContent=title;div.append(strong);
   actions.forEach(([label,fn])=>{const b=document.createElement('button');b.type='button';b.textContent=label;b.style.marginLeft='.7rem';b.addEventListener('click',fn);div.append(b);});
   container.append(div);
  }
  async function loadStatus(){
   try{const result=await api('Status');importReady=!!result.data.publicPlaylistImportAvailable;
    el('vuReadiness').textContent=importReady?'Public playlist imports are enabled. Review each playlist before confirming.':'Imports unavailable: '+(result.data.importBlockers||[]).join(' ');
   }catch(e){importReady=false;el('vuReadiness').textContent='Import readiness could not be verified: '+e.message;}
  }
  async function loadAccounts(){
   const list=el('vuAccounts');list.replaceChildren();
   try{
    const response=await api('Accounts');
    if(!response.data.length)list.textContent='No accounts connected.';
    response.data.forEach(account=>row(list,account.service+' · '+account.displayName,[
     ['Browse playlists',()=>browseAccount(account.service)],
     ['Disconnect',async()=>{if(!confirm('Disconnect '+account.service+'? Linked sources are removed; imported music remains.'))return;
      try{await api('Accounts/'+encodeURIComponent(account.service),'DELETE');msg('Account disconnected.');loadAccounts();}catch(e){msg(e.message);}}]
    ]));
   }catch(e){msg('Accounts unavailable: '+e.message);}
  }
  async function browseAccount(service){
   const list=el('vuAccountPlaylists');list.replaceChildren();
   try{
    const response=await api('Accounts/'+encodeURIComponent(service)+'/Playlists');
    if(!response.data.length)list.textContent='No playlists found.';
    response.data.forEach(playlist=>row(list,playlist.name,[['Match with Jellyfin',async()=>{
     try{const result=await api('Accounts/'+encodeURIComponent(service)+'/Playlists/'+encodeURIComponent(playlist.id)+'/Matches');
      msg(playlist.name+': '+result.data.matched+'/'+result.data.total+' tracks matched by metadata. No library changes made.');
     }catch(e){msg('Matching failed: '+e.message);}
    }],['View tracks',async()=>{
     try{const tracks=await api('Accounts/'+encodeURIComponent(service)+'/Playlists/'+encodeURIComponent(playlist.id)+'/Tracks');
      msg(playlist.name+': '+tracks.data.tracks.length+' tracks. Account imports require a licensed audio source and are not available.');
     }catch(e){msg('Tracks unavailable: '+e.message);}
    }]]));
   }catch(e){msg('Could not browse playlists: '+e.message);}
  }
  el('vuSpotifyConnect').addEventListener('click',async()=>{
   try{const response=await api('Accounts/Spotify/Connect','POST');window.open(response.data.authorizationUrl,'_blank','noopener,noreferrer');msg('Complete Spotify authorization in the new window, then reload Accounts.');}
   catch(e){msg('Spotify connection unavailable: '+e.message);}
  });
  el('vuAppleConnect').addEventListener('submit',async e=>{
   e.preventDefault();
   try{await api('Accounts/AppleMusic/Connect','POST',{developerToken:el('vuDeveloperToken').value,musicUserToken:el('vuMusicToken').value});
    el('vuAppleConnect').reset();msg('Apple Music connected.');loadAccounts();}
   catch(err){msg('Apple Music connection failed: '+err.message);}
  });
  async function loadSources(){
   const list=el('vuSources');list.replaceChildren();
   try{const response=await api('Sources');if(!response.data.length)list.textContent='No linked sources yet.';
    response.data.forEach(source=>row(list,source.name+' ('+source.service+', '+source.mode+')',[
     ['Preview',async()=>{try{const result=await api('Sources/'+encodeURIComponent(source.id)+'/Preview','POST');msg(result.data.trackCount+' tracks found. Import requires an enabled, ready server and explicit confirmation.');}catch(e){msg('Preview failed: '+e.message);}}],
     ['Refresh',async()=>{try{const result=await api('Sources/'+encodeURIComponent(source.id)+'/Refresh','POST');msg(result.data.initialBaseline?'Initial source snapshot saved.':result.data.added+' added, '+result.data.removed+' removed, '+result.data.changedMetadata+' metadata changes. No library changes made.');}catch(e){msg('Refresh failed: '+e.message);}}],
     ['Import',async()=>{if(!importReady){msg('Import is disabled. See requirements above.');return;}if(!confirm('Download this public playlist into the configured Jellyfin music library? Existing files will be kept.'))return;msg('Import started. This can take several minutes.');try{const result=await api('Sources/'+encodeURIComponent(source.id)+'/Import','POST');msg('Import queued. Job '+result.data.id+'. Open History to see progress and results.');}catch(e){msg('Import failed: '+e.message);}}],
     ['Switch mode',async()=>{const mode=source.mode==='once'?'ongoing':'once';if(!confirm('Switch this source to '+mode+'?'))return;try{await api('Sources/'+encodeURIComponent(source.id)+'/Mode','PATCH',{mode});msg('Source mode changed to '+mode+'.');loadSources();}catch(e){msg('Mode change failed: '+e.message);}}],
     ['Remove',async()=>{if(!confirm('Unlink source? Imported music stays untouched.'))return;try{await api('Sources/'+encodeURIComponent(source.id),'DELETE');msg('Source unlinked.');loadSources();}catch(e){msg('Remove failed: '+e.message);}}]
    ]));
   }catch(e){msg('Could not load sources: '+e.message);}
  }
  async function loadPending(){
   const list=el('vuPending');list.replaceChildren();
   try{const response=await api('PendingUpdates');if(!response.data.length)list.textContent='All caught up.';
    response.data.forEach(update=>row(list,'Source '+update.sourceId+' - review required',[
     ['Review',()=>{try{const diff=JSON.parse(update.diffJson);msg((diff.added||[]).length+' additions and '+(diff.removed||[]).length+' removals. Confirming will import public audio if ready; removed tracks will be kept.');}catch(e){msg('Cannot read pending update.');}}],
     ['Confirm and import',async()=>{if(!importReady){msg('Import is disabled. See requirements above.');return;}if(!confirm('Confirm this update and import new audio? Removed tracks will remain in your library.'))return;msg('Applying confirmed update...');try{const result=await api('PendingUpdates/'+encodeURIComponent(update.id)+'/Confirm','POST');msg('Update confirmed. '+result.data.import.completed+' tracks processed. Removed tracks kept.');loadPending();}catch(e){msg('Could not apply update: '+e.message);}}],
     ['Reject',async()=>{if(!confirm('Reject this pending update?'))return;try{await api('PendingUpdates/'+encodeURIComponent(update.id)+'/Reject','POST');loadPending();}catch(e){msg(e.message);}}]
    ]));
   }catch(e){msg('Could not load pending updates: '+e.message);}
  }
  async function loadHistory(){
   const runs=el('vuImports');runs.replaceChildren();
   try{const imports=await api('Imports');if(!imports.data.length)runs.textContent='No imports yet.';
    imports.data.forEach(job=>row(runs,job.status+' · '+job.completed+'/'+job.total+' processed · '+job.failed+' failed · '+job.message,[]));
   }catch(e){runs.textContent='Could not load import runs: '+e.message;}
   const list=el('vuHistory');list.replaceChildren();
   try{const response=await api('History');if(!response.data.length)list.textContent='No history yet.';
    response.data.forEach(item=>row(list,item.timestamp+' - '+item.action,[]));
   }catch(e){msg('Could not load history: '+e.message);}
  }
  root.querySelectorAll('[data-tab]').forEach(button=>button.addEventListener('click',()=>{
   root.querySelectorAll('[data-panel]').forEach(panel=>panel.hidden=panel.dataset.panel!==button.dataset.tab);
   ({accounts:loadAccounts,sources:loadSources,pending:loadPending,history:loadHistory})[button.dataset.tab]();
  }));
  el('vuInspect').addEventListener('click',async()=>{
   try{
    const result=await api('PreviewPublic','POST',{service:el('vuService').value,url:el('vuUrl').value});
    if(!el('vuName').value)el('vuName').value=result.data.name;
    if(!el('vuId').value)el('vuId').value=new URL(el('vuUrl').value).searchParams.get('list')||new URL(el('vuUrl').value).pathname.replace(/\/$/,'').split('/').pop();
    msg(result.data.trackCount+' tracks found. Review the details, then link the source.');
   }catch(e){msg('Could not inspect playlist: '+e.message);}
  });
  el('vuAdd').addEventListener('submit',async event=>{
   event.preventDefault();
   try{await api('Sources','POST',{service:el('vuService').value,name:el('vuName').value,externalId:el('vuId').value,url:el('vuUrl').value,mode:el('vuOngoing').checked?'ongoing':'once'});el('vuAdd').reset();msg('Source linked.');loadSources();}
   catch(e){msg('Could not link source: '+e.message);}
  });
  root.addEventListener('pageshow',()=>{loadStatus();loadSources();});
 })();
 