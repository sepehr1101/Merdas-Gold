(function () {
    const widgetId = "eyg2rz";

    function loadWidget() {
        const script = document.createElement("script");
        const widgetUrl = "https://www.goftino.com/widget/" + widgetId;
        const storedValue = localStorage.getItem("goftino_" + widgetId);

        script.async = true;
        script.src = storedValue ? widgetUrl + "?o=" + storedValue : widgetUrl;
        document.head.appendChild(script);
    }

    if (document.readyState === "complete") {
        loadWidget();
    } else {
        window.addEventListener("load", loadWidget, { once: true });
    }
})();
