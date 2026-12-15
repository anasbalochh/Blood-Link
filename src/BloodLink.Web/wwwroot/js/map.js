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
        maps[id] = { map: map, center: L.layerGroup().addTo(map), markers: L.layerGroup().addTo(map), heat: null, pick: null };
        setTimeout(() => map.invalidateSize(), 200);
        return true;
    }

    function setCenter(id, lat, lng, radiusKm, label, showMarker) {
        const m = maps[id];
        if (!m) return;
        m.center.clearLayers();
        if (showMarker === false) {
            m.map.setView([lat, lng], m.map.getZoom());
            return;
        }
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

    // Accident heatmap (leaflet.heat). points: [{latitude, longitude, intensity}]
    function setHeat(id, points) {
        const m = maps[id];
        if (!m) return;
        if (m.heat) { m.map.removeLayer(m.heat); m.heat = null; }
        const data = (points || []).map(function (p) { return [p.latitude, p.longitude, Math.max(0.2, Math.min(1, p.intensity / 3))]; });
        if (typeof L.heatLayer === "function") {
            m.heat = L.heatLayer(data, { radius: 28, blur: 22, maxZoom: 15, gradient: { 0.3: "#ffeb3b", 0.6: "#ff9800", 1.0: "#b71c1c" } }).addTo(m.map);
        } else {
            // Fallback when the heat plugin did not load: translucent circles.
            m.heat = L.layerGroup(data.map(function (d) {
                return L.circle([d[0], d[1]], { radius: 250 + 400 * d[2], stroke: false, fillColor: "#d32f2f", fillOpacity: 0.15 + 0.3 * d[2] });
            })).addTo(m.map);
        }
    }

    // Lets the user click the map to choose a location; calls back OnMapPicked(lat, lng).
    function enablePick(id, dotnetRef) {
        const m = maps[id];
        if (!m) return;
        m.map.on("click", function (e) {
            if (m.pick) m.map.removeLayer(m.pick);
            m.pick = L.marker(e.latlng).addTo(m.map);
            dotnetRef.invokeMethodAsync("OnMapPicked", e.latlng.lat, e.latlng.lng);
        });
    }

    function setPick(id, lat, lng) {
        const m = maps[id];
        if (!m) return;
        if (m.pick) m.map.removeLayer(m.pick);
        m.pick = L.marker([lat, lng]).addTo(m.map);
        m.map.setView([lat, lng], Math.max(m.map.getZoom(), 14));
    }

    // Browser geolocation; resolves to {lat, lng} or null.
    function locate() {
        return new Promise(function (resolve) {
            if (!navigator.geolocation) { resolve(null); return; }
            navigator.geolocation.getCurrentPosition(
                function (p) { resolve({ lat: p.coords.latitude, lng: p.coords.longitude }); },
                function () { resolve(null); },
                { enableHighAccuracy: true, timeout: 10000 });
        });
    }

    function dispose(id) {
        if (maps[id]) {
            maps[id].map.remove();
            delete maps[id];
        }
    }

    return { init: init, setCenter: setCenter, setMarkers: setMarkers, setHeat: setHeat, enablePick: enablePick, setPick: setPick, locate: locate, dispose: dispose };
})();
