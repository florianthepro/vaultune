(function () {
  'use strict';
  if (window.__vaultuneNavInstalled) return;
  window.__vaultuneNavInstalled = true;
  const destination = '#/configurationpage?name=VaultuneUser';
  let checking = false;
  let permitted = false;
  async function check() {
    if (checking || !window.ApiClient || typeof window.ApiClient.ajax !== 'function') return;
    checking = true;
    try {
      const result = await window.ApiClient.ajax({type:'GET',url:window.ApiClient.getUrl('Vaultune/Status'),dataType:'json'});
      permitted = !!result.data?.enabled;
    } catch (_) { permitted = false; }
    checking = false;
    render();
  }
  function render() {
    const existing = document.getElementById('vaultune-nav-link');
    if (!permitted) { if (existing) existing.remove(); return; }
    if (existing) return;
    const menu = document.querySelector('.mainDrawer-scrollContainer, .mainDrawer, nav[aria-label]');
    if (!menu) return;
    const link = document.createElement('a');
    link.id = 'vaultune-nav-link';
    link.href = destination;
    link.className = 'navMenuOption';
    link.textContent = 'Vaultune';
    link.setAttribute('aria-label', 'Open Vaultune');
    menu.appendChild(link);
  }
  const observer = new MutationObserver(() => render());
  observer.observe(document.documentElement, {childList:true,subtree:true});
  document.addEventListener('visibilitychange', () => { if (!document.hidden) check(); });
  window.addEventListener('hashchange', render);
  check();
})();
