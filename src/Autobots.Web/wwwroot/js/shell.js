// The shell tab of the screen page: an xterm.js terminal on the websocket of the screen gateway.
// Frames to the shell: [kind: u8][length: u32 big endian][payload]. Kind 0 is input, kind 1 is a
// resize with cols and rows as u16. Output comes back as raw bytes.
(() => {
  const host = document.getElementById("shell");
  if (!host) return;

  const token = document.querySelector("input[name=__RequestVerificationToken]")?.value ?? "";
  const maxRetries = 3;
  const stableMs = 10000;
  const encoder = new TextEncoder();

  const term = new Terminal({ cursorBlink: true, fontSize: 14, convertEol: false });
  const fit = new FitAddon.FitAddon();
  term.loadAddon(fit);
  term.open(host);
  fit.fit();

  let socket = null;
  let retries = 0;
  let openedAt = 0;

  const frame = (kind, payload) => {
    const out = new Uint8Array(5 + payload.length);
    out[0] = kind;
    new DataView(out.buffer).setUint32(1, payload.length);
    out.set(payload, 5);
    return out;
  };

  const sendSize = () => {
    if (socket?.readyState !== WebSocket.OPEN) return;
    const clamp = (n) => Math.min(1000, Math.max(1, n));
    const payload = new Uint8Array(4);
    const view = new DataView(payload.buffer);
    view.setUint16(0, clamp(term.cols));
    view.setUint16(2, clamp(term.rows));
    socket.send(frame(1, payload));
  };

  const start = async () => {
    const response = await fetch(host.dataset.terminalUrl, {
      method: "POST",
      headers: { RequestVerificationToken: token },
    });
    if (!response.ok) {
      const body = await response.json().catch(() => ({}));
      throw new Error(body.error ?? "The shell is not available.");
    }
    const { url } = await response.json();
    const target = new URL("websockify", new URL(url, location.href));
    target.protocol = target.protocol === "https:" ? "wss:" : "ws:";
    return target.toString();
  };

  const connect = async () => {
    let address;
    try {
      address = await start();
    } catch (error) {
      // A refusal is final: the lease is gone or the server has no shell.
      term.write(`\r\n[${error.message}]\r\n`);
      return;
    }

    socket = new WebSocket(address, ["binary"]);
    socket.binaryType = "arraybuffer";
    socket.onopen = () => {
      openedAt = Date.now();
      fit.fit();
      sendSize();
    };
    socket.onmessage = (event) => term.write(new Uint8Array(event.data));
    socket.onclose = () => {
      if (Date.now() - openedAt >= stableMs && openedAt > 0) retries = 0;
      openedAt = 0;
      if (retries < maxRetries) {
        retries += 1;
        term.write("\r\n[reconnecting]\r\n");
        setTimeout(connect, 1000);
      } else {
        term.write("\r\n[closed]\r\n");
      }
    };
  };

  term.onData((text) => {
    if (socket?.readyState === WebSocket.OPEN) socket.send(frame(0, encoder.encode(text)));
  });
  term.onResize(sendSize);
  window.addEventListener("resize", () => fit.fit());
  connect();
})();
