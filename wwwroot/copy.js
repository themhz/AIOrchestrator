// "Copy" buttons: <button data-copy="elementId"> copies that element's text. Done here, in the browser, so the click itself may write to the clipboard.
(() => {
    const fallback = text => {
        const area = document.createElement("textarea");
        area.value = text;
        area.style.position = "fixed";
        area.style.opacity = "0";
        document.body.appendChild(area);
        area.select();
        const ok = document.execCommand("copy");
        area.remove();
        return ok;
    };
    document.addEventListener("click", async event => {
        const button = event.target.closest?.("button[data-copy]");
        if (!button) return;
        const source = document.getElementById(button.dataset.copy);
        if (!source) return;
        let ok = false;
        try { await navigator.clipboard.writeText(source.textContent); ok = true; }
        catch { ok = fallback(source.textContent); }
        // only a class changes: the button's content belongs to the page's renderer
        button.classList.add(ok ? "is-copied" : "is-copy-failed");
        setTimeout(() => button.classList.remove("is-copied", "is-copy-failed"), 1600);
    }, true);
})();
