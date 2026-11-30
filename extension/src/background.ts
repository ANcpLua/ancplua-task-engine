// The toolbar button opens the side panel. Set on install and on every worker start, because the
// behavior is per profile and a reload of the extension resets it.
const openPanelOnClick = (): void => {
  chrome.sidePanel.setPanelBehavior({ openPanelOnActionClick: true }).catch((error: unknown) => {
    console.error("Could not make the toolbar button open the side panel:", error);
  });
};

chrome.runtime.onInstalled.addListener(openPanelOnClick);
openPanelOnClick();
