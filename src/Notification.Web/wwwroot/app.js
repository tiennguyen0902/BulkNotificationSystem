// Used by AppSession to show times in the browser's time zone.
// Date.getTimezoneOffset() returns "UTC minus local" in minutes.
window.appTimezoneOffsetMinutes = () => new Date().getTimezoneOffset();
