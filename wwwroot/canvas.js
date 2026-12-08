// Client-side only: node dragging, connection drawing and drag-to-connect (no server round-trips while dragging).
// The server (Home.razor) owns the data; the only call back is Connect(from, branch, to) when a link is dropped on a port.
window.orchestratorCanvas = (() => {
    const canvas = () => document.querySelector(".canvas");
    const isRunning = () => canvas()?.classList.contains("running");
    const nodeId = el => el.closest(".node").id.replace("node-", "");
    let dotNet = null;

    function center(el, canvasRect) {
        const r = el.getBoundingClientRect();
        return { x: r.left + r.width / 2 - canvasRect.left, y: r.top + r.height / 2 - canvasRect.top };
    }

    // The side a port is on, as the outward direction: an agent can be flipped/rotated (data-orient = side of its input port: 0 left, 1 top,
    // 2 right, 3 bottom; the output is on the opposite side). Every other node has the input on the left and the output on the right.
    const SIDES = [{ x: -1, y: 0 }, { x: 0, y: -1 }, { x: 1, y: 0 }, { x: 0, y: 1 }];
    function sideOf(port) {
        const o = +(port.closest(".node")?.dataset.orient ?? 0) || 0;
        return SIDES[port.classList.contains("in") ? o : (o + 2) % 4];
    }
    const RIGHT = SIDES[2], LEFT = SIDES[0];

    // A curve that leaves a along sa (outward from its port) and enters b from the outward side sb of its port.
    function curve(a, b, sa = RIGHT, sb = LEFT) {
        const ka = Math.max(40, (sa.x ? Math.abs(b.x - a.x) : Math.abs(b.y - a.y)) / 2);
        const kb = Math.max(40, (sb.x ? Math.abs(b.x - a.x) : Math.abs(b.y - a.y)) / 2);
        return `M ${a.x} ${a.y} C ${a.x + sa.x * ka} ${a.y + sa.y * ka}, ${b.x + sb.x * kb} ${b.y + sb.y * kb}, ${b.x} ${b.y}`;
    }

    // ---- connector paths -----------------------------------------------------------------------------------------------
    // A connection is drawn as a smooth curve from the output port to the input port. A connection that runs BACKWARD (its target is left of,
    // or only just right of, its source) is routed automatically around the nodes. The user can add waypoints to any connection (double-click
    // on it), drag them, and remove them (double-click on a waypoint): the path then goes through them. Waypoints are plain canvas
    // coordinates, kept here like the node positions (the page reads them to save a workflow and sets them to load one).
    const NS = "http://www.w3.org/2000/svg";
    const MAX_WAYPOINTS = 20;
    const wps = new Map();                       // "from|to|port" -> [{x, y}]
    const keyOf = el => el.dataset.from + "|" + el.dataset.to + "|" + (el.dataset.port ?? "");
    const dist = (p, q) => Math.hypot(q.x - p.x, q.y - p.y);
    const r1 = v => Math.round(v * 10) / 10;

    // Smooth curve through all points: cubic Béziers whose control points follow the direction of the path at every point (the line from its
    // neighbour before to its neighbour after), a third of the segment long, so corners are rounded without overshooting. It leaves the first
    // point along sa (the side of the output port) and enters the last one against sb (the side of the input port): horizontally for an unrotated agent.
    function smooth(pts, sa = RIGHT, sb = LEFT) {
        const n = pts.length;
        const dir = pts.map((p, i) => {
            if (i === 0) return sa;
            if (i === n - 1) return { x: -sb.x, y: -sb.y };
            const dx = pts[i + 1].x - pts[i - 1].x, dy = pts[i + 1].y - pts[i - 1].y, len = Math.hypot(dx, dy) || 1;
            return { x: dx / len, y: dy / len };
        });
        let d = "M " + r1(pts[0].x) + " " + r1(pts[0].y);
        for (let i = 0; i < n - 1; i++) {
            const p = pts[i], q = pts[i + 1], k = Math.max(20, dist(p, q) / 3);
            d += " C " + r1(p.x + dir[i].x * k) + " " + r1(p.y + dir[i].y * k) + ", " + r1(q.x - dir[i + 1].x * k) + " " + r1(q.y - dir[i + 1].y * k) + ", " + r1(q.x) + " " + r1(q.y);
        }
        return d;
    }

    // A backward connection: out of the source to the right, over (or under) every node in the way, into the target from the left.
    // Returns the points to pass through, or null for a connection that runs forward (it keeps its normal curve).
    function autoRoute(a, b, rects, height) {
        if (b.x >= a.x + 60) return null;
        const M = 36, exit = { x: a.x + M, y: a.y }, entry = { x: b.x - M, y: b.y };
        const lo = Math.min(exit.x, entry.x), hi = Math.max(exit.x, entry.x);
        const hit = rects.filter(r => r.right > lo && r.left < hi);
        const top = Math.min(a.y, b.y, ...hit.map(r => r.top)), bottom = Math.max(a.y, b.y, ...hit.map(r => r.bottom));
        const above = top - M, below = bottom + M;
        const cost = y => Math.abs(a.y - y) + Math.abs(b.y - y);
        let y = cost(above) <= cost(below) ? above : below;
        if (y < 10 && below < height - 4) y = below;                   // never outside the canvas
        else if (y > height - 10 && above > 10) y = above;
        return [exit, { x: exit.x, y }, { x: entry.x, y }, entry];
    }

    // Everything needed to draw the connections once: where the ports and the nodes are.
    function layout(c) {
        const cr = c.getBoundingClientRect();
        const rects = [...c.querySelectorAll(".node")].map(n => {
            const r = n.getBoundingClientRect();
            return { left: r.left - cr.left, right: r.right - cr.left, top: r.top - cr.top, bottom: r.bottom - cr.top };
        });
        return { c, cr, rects, height: cr.height };
    }

    function ends(edge, L) {
        // An IF node has two output ports (data-port="true"/"false"); other nodes have one.
        const port = edge.dataset.port ? '[data-port="' + edge.dataset.port + '"]' : "";
        const from = L.c.querySelector("#node-" + edge.dataset.from + " .port.out" + port);
        const to = L.c.querySelector("#node-" + edge.dataset.to + " .port.in");
        return from && to ? { a: center(from, L.cr), b: center(to, L.cr), sa: sideOf(from), sb: sideOf(to) } : null;
    }

    // The points a connection passes through between its ports: the user's waypoints, else the automatic route (backward), else none.
    // The automatic route only knows the default layout (out right, in left): with a flipped or rotated port the plain curve is used.
    const through = (edge, e, L) => wps.get(keyOf(edge)) ?? (e.sa === RIGHT && e.sb === LEFT ? autoRoute(e.a, e.b, L.rects, L.height) : null) ?? [];

    function drawEdges(L) {
        L.c.querySelectorAll("path[data-from]").forEach(edge => {
            const e = ends(edge, L);
            if (!e) return;
            const pts = through(edge, e, L);
            edge.setAttribute("d", pts.length ? smooth([e.a, ...pts, e.b], e.sa, e.sb) : curve(e.a, e.b, e.sa, e.sb));
        });
    }

    // Waypoint handles are shown on the selected connection only.
    function syncHandles(c) {
        const g = c.querySelector(".wps");
        if (!g) return;
        const sel = c.querySelector("path.edge.selected");
        const key = sel ? keyOf(sel) : null, pts = key ? (wps.get(key) ?? []) : [];
        const sig = key ? key + "|" + pts.map(p => p.x + "," + p.y).join(";") : "";
        if (g.dataset.sig === sig) return;
        g.dataset.sig = sig;
        g.replaceChildren();
        pts.forEach((p, i) => {
            const el = document.createElementNS(NS, "circle");
            el.setAttribute("class", "wp");
            el.setAttribute("r", "6");
            el.setAttribute("cx", p.x);
            el.setAttribute("cy", p.y);
            el.dataset.key = key;
            el.dataset.i = i;
            g.appendChild(el);
        });
    }

    function draw() {
        const c = canvas();
        if (!c) return;
        const present = new Set([...c.querySelectorAll("path.edge[data-from]")].map(keyOf));
        for (const k of [...wps.keys()]) if (!present.has(k)) wps.delete(k); // a connection that is gone takes its path with it
        drawEdges(layout(c));
        syncHandles(c);
        followLogs(c);
    }

    // The live-activity lists follow the newest event, unless the user scrolled up to read (data-stick = "0"): then they are left where they are.
    function toBottom(el) { el.scrollTop = el.scrollHeight; el.dataset.pos = el.scrollTop; } // pos: where WE scrolled to (to tell our scrolling from the user's)
    function followLogs(c) {
        c.querySelectorAll(".live-log").forEach(el => { if (el.dataset.stick !== "0") toBottom(el); });
    }
    // At the bottom (within a few pixels) = follow. Higher up = the user is reading: leave it alone. The scroll event our own scrolling causes does
    // not count as the user leaving the bottom (more events may have been added since).
    document.addEventListener("scroll", e => {
        const el = e.target;
        if (!el?.classList?.contains("live-log")) return;
        const near = el.scrollHeight - el.scrollTop - el.clientHeight < 24;
        const ours = Math.abs(el.scrollTop - Number(el.dataset.pos ?? -1)) < 2;
        if (near) el.dataset.stick = "1";
        else if (!ours) el.dataset.stick = "0";
    }, true);
    // A list that was collapsed cannot be scrolled: when it is opened it shows the newest event (unless the user had scrolled up in it before).
    document.addEventListener("toggle", e => {
        const d = e.target;
        if (d?.classList?.contains("live-activity") && d.open) {
            const el = d.querySelector(".live-log");
            if (el && el.dataset.stick !== "0") toBottom(el);
        }
    }, true);

    function segDist(p, a, b) {
        const dx = b.x - a.x, dy = b.y - a.y, len2 = dx * dx + dy * dy;
        const t = len2 === 0 ? 0 : Math.max(0, Math.min(1, ((p.x - a.x) * dx + (p.y - a.y) * dy) / len2));
        return Math.hypot(p.x - (a.x + t * dx), p.y - (a.y + t * dy));
    }

    // Add a waypoint (double-click on a connection) where the user clicked, between the two points of the path it is closest to. A connection
    // that was routed automatically keeps that route: its route points become waypoints too.
    function addWaypoint(edge, p) {
        const L = layout(canvas()), e = ends(edge, L);
        if (!e) return;
        const pts = [...through(edge, e, L)];
        if (pts.length >= MAX_WAYPOINTS) return;
        const line = [e.a, ...pts, e.b];
        let best = 0, bestD = Infinity;
        for (let i = 0; i < line.length - 1; i++) {
            const d = segDist(p, line[i], line[i + 1]);
            if (d < bestD) { bestD = d; best = i; }
        }
        pts.splice(best, 0, p);
        wps.set(keyOf(edge), pts.map(q => ({ x: Math.max(0, Math.round(q.x)), y: Math.max(0, Math.round(q.y)) })));
        draw();
    }

    document.addEventListener("dblclick", e => {
        if (isRunning()) return;
        const handle = e.target.closest?.(".wp");
        if (handle) {
            const pts = wps.get(handle.dataset.key);
            if (pts) { pts.splice(+handle.dataset.i, 1); if (pts.length === 0) wps.delete(handle.dataset.key); }
            draw();
            return;
        }
        const hit = e.target.closest?.(".edge-hit");
        if (!hit) return;
        const key = keyOf(hit);
        const edge = [...canvas().querySelectorAll("path.edge[data-from]")].find(x => keyOf(x) === key);
        const cr = canvas().getBoundingClientRect();
        if (edge) addWaypoint(edge, { x: e.clientX - cr.left, y: e.clientY - cr.top });
    });

    // A click on a waypoint handle (also the click that ends a drag) must not reach the canvas: that would deselect the connection.
    document.addEventListener("click", e => { if (e.target.closest?.(".wp")) e.stopPropagation(); }, true);

    // Dragging a waypoint
    let wpDrag = null;
    document.addEventListener("pointerdown", e => {
        const handle = e.target.closest?.(".wp");
        if (!handle || isRunning()) return;
        e.preventDefault();
        wpDrag = { key: handle.dataset.key, i: +handle.dataset.i, el: handle };
        handle.setPointerCapture(e.pointerId);
    });

    // Node dragging (by header)
    let drag = null;
    document.addEventListener("pointerdown", e => {
        const header = e.target.closest(".node-header");
        if (!header || e.target.closest("button")) return;
        const node = header.parentElement;
        drag = { node, x: e.clientX, y: e.clientY, left: node.offsetLeft, top: node.offsetTop };
        header.setPointerCapture(e.pointerId);
        node.classList.add("dragging");
    });

    // Connection dragging (from an output port to an input port)
    let link = null;
    document.addEventListener("pointerdown", e => {
        const port = e.target.closest(".port.out");
        if (!port || isRunning()) return; // connection editing is disabled while the workflow runs
        e.preventDefault();
        link = { from: nodeId(port), port, branch: port.dataset.port ?? null };
        canvas().classList.add("connecting");
    });

    document.addEventListener("pointermove", e => {
        if (wpDrag) {
            const pts = wps.get(wpDrag.key), cr = canvas().getBoundingClientRect();
            if (pts && pts[wpDrag.i]) {
                const x = Math.max(0, Math.round(e.clientX - cr.left)), y = Math.max(0, Math.round(e.clientY - cr.top));
                pts[wpDrag.i] = { x, y };
                wpDrag.el.setAttribute("cx", x);
                wpDrag.el.setAttribute("cy", y);
                drawEdges(layout(canvas()));
            }
        }
        if (drag) {
            drag.node.style.left = Math.max(0, drag.left + e.clientX - drag.x) + "px";
            drag.node.style.top = Math.max(0, drag.top + e.clientY - drag.y) + "px";
            draw();
        }
        if (link) {
            const cr = canvas().getBoundingClientRect();
            const sa = sideOf(link.port);
            canvas().querySelector(".preview").setAttribute("d",
                curve(center(link.port, cr), { x: e.clientX - cr.left, y: e.clientY - cr.top }, sa, { x: -sa.x, y: -sa.y }));
        }
    });

    const end = e => {
        wpDrag = null;
        drag?.node.classList.remove("dragging");
        drag = null;
        if (!link) return;
        const target = e.type === "pointerup" ? document.elementFromPoint(e.clientX, e.clientY)?.closest(".port.in") : null;
        if (target) dotNet?.invokeMethodAsync("Connect", link.from, link.branch, nodeId(target));
        canvas().querySelector(".preview").removeAttribute("d");
        canvas().classList.remove("connecting");
        link = null;
    };
    document.addEventListener("pointerup", end);
    document.addEventListener("pointercancel", end);
    window.addEventListener("resize", draw);
    document.addEventListener("DOMContentLoaded", draw);

    // Node positions live on the page (nodes are dragged here): read them to save a workflow, set them to load one.
    function getPositions() {
        const positions = {};
        document.querySelectorAll(".canvas .node").forEach(n => (positions[n.id.replace("node-", "")] = { x: n.offsetLeft, y: n.offsetTop }));
        return positions;
    }

    function setPositions(positions) {
        for (const [id, p] of Object.entries(positions)) {
            const node = document.getElementById("node-" + id);
            if (node) { node.style.left = p.x + "px"; node.style.top = p.y + "px"; }
        }
        draw();
    }

    // Waypoints live here too: read them to save a workflow, set them to load one (replaces all), or reset the path of one connection.
    function getWaypoints() {
        draw(); // drops the paths of connections that are gone
        return [...wps].filter(([, pts]) => pts.length > 0).map(([k, pts]) => {
            const [from, to, port] = k.split("|");
            return { from, to, port: port || null, points: pts.map(p => ({ x: Math.round(p.x), y: Math.round(p.y) })) };
        });
    }

    function setWaypoints(list) {
        wps.clear();
        for (const w of list ?? []) wps.set(w.from + "|" + w.to + "|" + (w.port ?? ""), w.points.map(p => ({ x: p.x, y: p.y })));
        draw();
    }

    function resetWaypoints(from, to, port) {
        wps.delete(from + "|" + to + "|" + (port ?? ""));
        draw();
    }

    // Show one element (the first of the "|" separated selectors that exists): unfold what hides it, scroll to it, focus it and mark it for a while.
    // The panel it is in may still be rendering, so it is looked for a few times. Nothing is clicked or changed.
    let marked, markTimer, goToken = 0;
    function goTo(selectors) {
        const token = ++goToken;
        const wanted = selectors.split("|");
        let tries = 0;
        const look = () => {
            if (token !== goToken) return;
            tries++;
            // a fallback is only taken once the wanted element has had time to appear
            const choices = tries < 10 ? wanted.slice(0, 1) : wanted;
            const el = choices.map(s => document.querySelector(s)).find(e => e);
            if (!el) { if (tries < 40) setTimeout(look, 100); return; }
            for (let d = el; d; d = d.parentElement) if (d.tagName === "DETAILS") d.open = true;
            if (!el.matches("input, select, textarea, button, [tabindex]")) el.setAttribute("tabindex", "-1");
            el.scrollIntoView({ block: el.offsetHeight > window.innerHeight * 0.6 ? "start" : "center", inline: "nearest" });
            el.focus({ preventScroll: true });
            clearTimeout(markTimer);
            marked?.classList.remove("nav-hit");
            marked = el;
            el.classList.add("nav-hit");
            markTimer = setTimeout(() => el.classList.remove("nav-hit"), 6000);
        };
        setTimeout(look, 0);
    }

    return { draw, getPositions, goTo, setPositions, getWaypoints, setWaypoints, resetWaypoints, init: ref => (dotNet = ref) };
})();
