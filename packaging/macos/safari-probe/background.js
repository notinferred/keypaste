const host = "com.keypaste.app";
const port = browser.runtime.connectNative(host);

async function roundTrip() {
    const reply = await browser.runtime.sendNativeMessage(host, { probe: "start" });
    if (reply?.received === true) {
        await browser.runtime.sendNativeMessage(host, { probe: "ack" });
    }
}

port.onMessage.addListener(roundTrip);
roundTrip();
