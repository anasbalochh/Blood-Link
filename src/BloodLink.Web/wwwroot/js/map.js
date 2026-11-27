// Leaflet + OpenStreetMap interop used by the LeafletMap Blazor component.
window.bloodLinkMap = (function () {
    const maps = {};

    function init(id, lat, lng, zoom) {
        dispose(id);
        const el = document.getElementById(id);
        if (!el || typeof L === "undefined") return false;
        const map = L.map(el).setView([lat, lng], zoom);
        L.tileLayer("https://{s}.tile.openstreetmap.org/{z}/{x}/{y}.png", {
            maxZoom: 19,
            attribution: "&copy; OpenStreetMap contributors"
        }).addTo(map);
        maps[id] = { map: map, center: L.layerGroup().addTo(map), markers: L.layerGroup().addTo(map) };
        setTimeout(() => map.invalidateSize(), 200);
        return true;
    }

    function setCenter(id, lat, lng, radiusKm, label) {
        const m = maps[id];
        if (!m) return;
        m.center.clearLayers();
        L.marker([lat, lng]).bindPopup(label || "Hospital").addTo(m.center);
        if (radiusKm > 0) {
            const circle = L.circle([lat, lng], { radius: radiusKm * 1000, color: "#C62828", weight: 1, fillOpacity: 0.06 }).addTo(m.center);
            m.map.fitBounds(circle.getBounds(), { padding: [10, 10] });
        } else {
            m.map.setView([lat, lng], m.map.getZoom());
        }
    }

    function setMarkers(id, markers, dotnetRef) {
        const m = maps[id];
        if (!m) return;
        m.markers.clearLayers();
        (markers || []).forEach(function (p) {
            const marker = L.circleMarker([p.lat, p.lng], {
                radius: 9, color: "#ffffff", weight: 2, fillColor: p.color || "#C62828", fillOpacity: 0.95
            }).bindTooltip(p.label, { direction: "top" });
            if (p.popup) marker.bindPopup(p.popup);
            marker.on("click", function () {
                if (dotnetRef) dotnetRef.invokeMethodAsync("OnMarkerClicked", p.id);
            });
            marker.addTo(m.markers);
        });
    }

    function dispose(id) {
        if (maps[id]) {
            maps[id].map.remove();
            delete maps[id];
        }
    }

    return { init: init, setCenter: setCenter, setMarkers: setMarkers, dispose: dispose };
})();
