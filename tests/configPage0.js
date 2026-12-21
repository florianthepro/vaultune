
  (function(){
    const root=document.querySelector('#VaultuneConfigPage');
    const services=['Spotify','AppleMusic','YouTubeMusic','SoundCloud'];
    let config=null;
    function message(s){root.querySelector('#vaultuneMessage').textContent=s;}
    root.addEventListener('pageshow',async function(){
      try {
        config=await ApiClient.getPluginConfiguration('bca119e4-61f7-48be-9e2b-774de8455c6b');
        try{
          const overview=await ApiClient.ajax({type:'GET',url:ApiClient.getUrl('Vaultune/Admin/Overview'),dataType:'json'});
          root.querySelector('#vuOverview').textContent=overview.data.sources+' sources · '+overview.data.pendingUpdates+' pending updates · '+overview.data.historyEntries+' history entries';
        }catch(_){root.querySelector('#vuOverview').textContent='Overview unavailable';}
        try{
          const result=await ApiClient.ajax({type:'GET',url:ApiClient.getUrl('Vaultune/Admin/Status'),dataType:'json'});
          root.querySelector('#vuToolStatus').textContent=result.data.tools.map(t=>t.name+': '+t.message).join(' | ');
        }catch(_){root.querySelector('#vuToolStatus').textContent='Tool checks unavailable. Do not enable imports until verified.';}
        root.querySelector('#vaultuneEnabled').checked=config.Enabled;
        root.querySelector('#vuEnableImports').checked=!!config.EnablePublicImports;
        root.querySelector('#vaultuneQuota').value=config.MaxSourcesPerUser;
        root.querySelector('#vaultuneInterval').value=config.CheckIntervalHours;
        root.querySelector('#vuMaxPlaylist').value=config.MaxTracksPerPlaylist;
        root.querySelector('#vuMaxUser').value=config.MaxTracksPerUser;
        root.querySelector('#vuRetention').value=config.HistoryRetentionDays;
        root.querySelector('#vuAutoSync').checked=config.AllowAutoSync;
        root.querySelector('#vuLibrary').value=config.DefaultLibraryPath;
        root.querySelector('#vuSpotifyClient').value=config.SpotifyClientId||'';
        root.querySelector('#vuSpotifyRedirect').value=config.SpotifyRedirectUri||'';
        const holder=root.querySelector('#vaultuneServices');holder.replaceChildren();
        services.forEach(s=>{const label=document.createElement('label');label.className='inputContainer';const input=document.createElement('input');input.type='checkbox';input.checked=config.EnabledServices.includes(s);input.dataset.service=s;label.append(input,document.createTextNode(' '+s));holder.append(label);});
      }catch(e){message('Could not load settings: '+e.message);}
    });
    root.querySelector('#vuUserApply').addEventListener('click',function(){
      if(!config)return;
      const id=root.querySelector('#vuUserId').value.trim();
      if(!/^[a-f0-9-]{32,36}$/i.test(id)){message('Enter a valid Jellyfin user GUID.');return;}
      config.Users=config.Users||[];
      let user=config.Users.find(u=>u.UserId===id);
      if(!user){user={UserId:id,Enabled:false,CanAddSources:true,CanConfirm:true,CanAutoSync:true,Services:services.slice(),MaxSources:null};config.Users.push(user);}
      user.Enabled=root.querySelector('#vuUserEnabled').checked;
      user.CanAddSources=root.querySelector('#vuUserSources').checked;
      user.CanConfirm=root.querySelector('#vuUserConfirm').checked;
      user.CanAutoSync=root.querySelector('#vuUserSync').checked;
      message('User permissions staged. Click Save settings to persist.');
    });
    root.querySelector('#vuUserId').addEventListener('change',function(){
      if(!config)return;
      const user=(config.Users||[]).find(u=>u.UserId===this.value.trim());
      root.querySelector('#vuUserEnabled').checked=!!user?.Enabled;
      root.querySelector('#vuUserSources').checked=user?.CanAddSources??true;
      root.querySelector('#vuUserConfirm').checked=user?.CanConfirm??true;
      root.querySelector('#vuUserSync').checked=user?.CanAutoSync??true;
    });
    root.querySelector('#vaultuneForm').addEventListener('submit',async function(e){
      e.preventDefault();if(!config)return;
      config.Enabled=root.querySelector('#vaultuneEnabled').checked;
      config.EnablePublicImports=root.querySelector('#vuEnableImports').checked;
      config.MaxSourcesPerUser=Number(root.querySelector('#vaultuneQuota').value);
      config.CheckIntervalHours=Number(root.querySelector('#vaultuneInterval').value);
      config.MaxTracksPerPlaylist=Number(root.querySelector('#vuMaxPlaylist').value);
      config.MaxTracksPerUser=Number(root.querySelector('#vuMaxUser').value);
      config.HistoryRetentionDays=Number(root.querySelector('#vuRetention').value);
      config.AllowAutoSync=root.querySelector('#vuAutoSync').checked;
      config.EnabledServices=Array.from(root.querySelectorAll('[data-service]:checked')).map(x=>x.dataset.service);
      config.DefaultLibraryPath=root.querySelector('#vuLibrary').value.trim();
      config.SpotifyClientId=root.querySelector('#vuSpotifyClient').value.trim();
      config.SpotifyRedirectUri=root.querySelector('#vuSpotifyRedirect').value.trim();
      try{await ApiClient.updatePluginConfiguration('bca119e4-61f7-48be-9e2b-774de8455c6b',config);message('Settings saved.');}
      catch(err){message('Could not save: '+err.message);}
    });
  })();
  