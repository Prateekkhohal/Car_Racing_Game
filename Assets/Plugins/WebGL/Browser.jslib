mergeInto(LibraryManager.library, {
  // 1 when the page runs in Safari (desktop or iOS), which has its own WebGL performance profile.
  BrowserIsSafari: function () {
    var u = navigator.userAgent;
    return (/Safari/.test(u) && !/Chrome|Chromium|CriOS|Edg|OPR|Firefox|FxiOS/.test(u)) ? 1 : 0;
  }
});
