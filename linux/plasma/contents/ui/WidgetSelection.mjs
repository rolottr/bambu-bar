// Shared Plasma widget printer selection logic so it can be exercised locally without Plasma Shell.

export function missingPrinterName(snapshot, serial) {
    const value = String(serial || "");
    const models = snapshot?.modelPrefixes || {};
    return models[value.slice(0, 3).toUpperCase()] || value;
}

export function resolveWidgetSnapshot(snapshot, configuredPrinter, fallbackTranslate = key => key) {
    const states = snapshot?.widgetPrinters || [];
    if (!states.length) return null;
    const chosen = String(configuredPrinter || "");
    const match = states.find(p => String(p.id || "").toLowerCase() === chosen.toLowerCase());
    if (match?.state) return match.state;
    if (!chosen) return null;
    const labels = snapshot?.labels || {};
    const t = key => labels[key] || fallbackTranslate(key);
    const offline = t("Offline");
    const waiting = t("Waiting for the printer");
    return {
        serial: chosen,
        name: missingPrinterName(snapshot, chosen),
        link: "offline",
        live: false,
        state: "idle",
        caption: offline,
        stateColor: "#9EA8B3",
        headline: offline,
        stateLine: waiting,
        detail: t("No connection"),
        info: waiting,
        progress: 0,
        temps: [],
        spools: [],
        art: "",
    };
}

export function printerOptions(snapshot, configuredPrinter, automaticLabel = "Automatic") {
    const printers = snapshot?.printers || [];
    const items = [{ id: "", name: automaticLabel }, ...printers];
    const chosen = String(configuredPrinter || "");
    if (chosen && !printers.some(p => String(p.id || "").toLowerCase() === chosen.toLowerCase())) {
        items.push({ id: chosen, name: missingPrinterName(snapshot, chosen) });
    }
    return items;
}
