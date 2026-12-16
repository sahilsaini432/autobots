// Draws the charts and diagrams of a page. The server sends a chart as a code block with JSON, and a diagram as a
// mermaid element. Text goes into the SVG as text nodes only, so page content cannot add markup.
(() => {
  const NS = "http://www.w3.org/2000/svg";
  const colors = ["#2563eb", "#16a34a", "#d97706", "#db2777", "#7c3aed", "#0d9488", "#dc2626", "#64748b"];

  const el = (name, attrs, parent) => {
    const node = document.createElementNS(NS, name);
    for (const [k, v] of Object.entries(attrs)) node.setAttribute(k, String(v));
    if (parent) parent.appendChild(node);
    return node;
  };
  const text = (parent, x, y, value, attrs = {}) => {
    const node = el("text", { x, y, fill: "currentColor", "font-size": 12, ...attrs }, parent);
    node.textContent = String(value);
    return node;
  };

  function parse(code) {
    try {
      const spec = JSON.parse(code.textContent);
      const labels = Array.isArray(spec.labels) ? spec.labels.map(String).slice(0, 100) : [];
      const series = (Array.isArray(spec.series) ? spec.series : [])
        .slice(0, 8)
        .map((s) => ({ name: String(s?.name ?? ""), values: (Array.isArray(s?.values) ? s.values : []).map(Number).slice(0, 100) }));
      if (!labels.length || !series.length) return null;
      return { type: ["bar", "line", "pie"].includes(spec.type) ? spec.type : "bar", title: spec.title ? String(spec.title) : "", labels, series };
    } catch {
      return null;
    }
  }

  function axes(spec) {
    const W = 640, H = 320, L = 48, R = 16, T = 16, B = 40;
    const svg = el("svg", { viewBox: `0 0 ${W} ${H}`, role: "img" });
    const values = spec.series.flatMap((s) => s.values.filter(Number.isFinite));
    const max = Math.max(0, ...values), min = Math.min(0, ...values);
    const span = max - min || 1;
    const y = (v) => T + (H - T - B) * (1 - (v - min) / span);
    for (let i = 0; i <= 4; i++) {
      const v = min + (span * i) / 4;
      el("line", { x1: L, x2: W - R, y1: y(v), y2: y(v), stroke: "currentColor", "stroke-opacity": 0.15 }, svg);
      text(svg, L - 6, y(v) + 4, Number(v.toPrecision(3)), { "text-anchor": "end", "fill-opacity": 0.7 });
    }
    const step = (W - L - R) / spec.labels.length;
    spec.labels.forEach((label, i) => text(svg, L + step * (i + 0.5), H - B + 16, label.length > 14 ? label.slice(0, 13) + "…" : label, { "text-anchor": "middle", "fill-opacity": 0.7 }));
    return { svg, y, step, L, zero: y(0) };
  }

  function bar(spec) {
    const { svg, y, step, L, zero } = axes(spec);
    const n = spec.series.length, width = (step * 0.7) / n;
    spec.series.forEach((s, si) =>
      s.values.forEach((v, i) => {
        if (!Number.isFinite(v)) return;
        const top = Math.min(y(v), zero);
        el("rect", { x: L + step * i + step * 0.15 + width * si, y: top, width: Math.max(1, width - 2), height: Math.abs(zero - y(v)), fill: colors[si % colors.length], rx: 2 }, svg);
      }));
    return svg;
  }

  function line(spec) {
    const { svg, y, step, L } = axes(spec);
    spec.series.forEach((s, si) => {
      const points = s.values.map((v, i) => (Number.isFinite(v) ? `${L + step * (i + 0.5)},${y(v)}` : null)).filter(Boolean);
      el("polyline", { points: points.join(" "), fill: "none", stroke: colors[si % colors.length], "stroke-width": 2 }, svg);
    });
    return svg;
  }

  function pie(spec) {
    const svg = el("svg", { viewBox: "0 0 320 320", role: "img" });
    const values = spec.series[0].values.map((v) => (Number.isFinite(v) && v > 0 ? v : 0));
    const total = values.reduce((a, b) => a + b, 0) || 1;
    let angle = -Math.PI / 2;
    values.forEach((v, i) => {
      const next = angle + (2 * Math.PI * v) / total;
      const large = next - angle > Math.PI ? 1 : 0;
      const p = (a) => `${160 + 140 * Math.cos(a)},${160 + 140 * Math.sin(a)}`;
      if (v >= total) el("circle", { cx: 160, cy: 160, r: 140, fill: colors[0] }, svg);
      else if (v > 0) el("path", { d: `M160,160 L${p(angle)} A140,140 0 ${large} 1 ${p(next)} Z`, fill: colors[i % colors.length] }, svg);
      angle = next;
    });
    return svg;
  }

  function legend(names) {
    const list = document.createElement("div");
    list.className = "legend";
    names.forEach((name, i) => {
      const item = document.createElement("span");
      const swatch = document.createElement("span");
      swatch.className = "swatch";
      swatch.style.background = colors[i % colors.length];
      item.append(swatch, document.createTextNode(name));
      list.appendChild(item);
    });
    return list;
  }

  function drawCharts(root) {
    root.querySelectorAll("pre > code.language-chart").forEach((code) => {
      const spec = parse(code);
      if (!spec) return;
      const figure = document.createElement("figure");
      figure.className = "page-chart";
      if (spec.title) {
        const caption = document.createElement("figcaption");
        caption.textContent = spec.title;
        figure.appendChild(caption);
      }
      const svg = spec.type === "pie" ? pie(spec) : spec.type === "line" ? line(spec) : bar(spec);
      svg.setAttribute("aria-label", spec.title || "Chart");
      figure.appendChild(svg);
      const names = spec.type === "pie" ? spec.labels : spec.series.map((s) => s.name);
      if (names.some(Boolean)) figure.appendChild(legend(names));
      code.parentElement.replaceWith(figure);
    });
  }

  let mermaidLoad;
  function drawDiagrams(root) {
    const nodes = [...root.querySelectorAll(".mermaid:not([data-processed])")];
    if (!nodes.length) return;
    mermaidLoad ??= new Promise((resolve, reject) => {
      const script = document.createElement("script");
      script.src = "/lib/mermaid/mermaid.min.js";
      script.onload = () => {
        const dark = matchMedia("(prefers-color-scheme: dark)").matches;
        window.mermaid.initialize({ startOnLoad: false, securityLevel: "strict", theme: dark ? "dark" : "default" });
        resolve(window.mermaid);
      };
      script.onerror = reject;
      document.head.appendChild(script);
    });
    mermaidLoad.then((mermaid) => mermaid.run({ nodes })).catch(() => {});
  }

  function draw(root) {
    drawCharts(root);
    drawDiagrams(root);
  }

  const page = document.getElementById("page");
  if (!page) return;
  draw(page);
  page.addEventListener("live:updated", () => draw(page));
})();
