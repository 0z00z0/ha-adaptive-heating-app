/*
	Served at _content/AdaptiveHeating.Page/heating-frame.js, for the page inside a Home Assistant frame.

	The dashboard card's page tells the card its height, which changes with what the tile shows.

	Every other page asks Home Assistant's app panel for its route and goes to the tail it is handed, so a link to
	/app/<slug>/room/<area_id> opens that room, also when the panel is already open. Only a tail that changed
	moves the page: the panel repeats the same one whenever it resizes.

	The first move replaces the frame's history entry instead of adding one, so one Back from the room returns to
	Home Assistant's previous page. Adding one left the app's start page between the two, and going back to it
	made the panel hand the tail again.
*/
(function () {
	'use strict';

	if (window.parent === window) {
		return;
	}

	if (/\/card$/.test(window.location.pathname)) {
		var tell = function () {
			window.parent.postMessage({ type: 'adaptive-heating/height', height: Math.ceil(document.body.getBoundingClientRect().height) }, '*');
		};

		// The body, which the card page lets shrink to the tile: Blazor replaces the tile's own elements as it starts.
		new ResizeObserver(tell).observe(document.body);
		tell();
		return;
	}

	var last = null;
	var moved = false;

	window.addEventListener('message', function (event) {
		var data = event.data;

		if (event.source !== window.parent || !data || data.type !== 'home-assistant/properties' || !data.route) {
			return;
		}

		var tail = String(data.route.path || '').replace(/^\/+/, '');

		if (tail === last) {
			return;
		}

		last = tail;

		if (!tail) {
			return;
		}

		var target = new URL(tail, document.baseURI).href;

		var replace = !moved;

		moved = true;

		if (window.Blazor && window.Blazor.navigateTo) {
			window.Blazor.navigateTo(target, { replaceHistoryEntry: replace });
		} else if (replace) {
			window.location.replace(target);
		} else {
			window.location.assign(target);
		}
	});

	window.parent.postMessage({ type: 'home-assistant/subscribe-properties' }, '*');
})();
