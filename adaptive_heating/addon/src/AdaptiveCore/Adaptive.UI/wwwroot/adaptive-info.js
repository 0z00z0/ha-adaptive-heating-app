/* Served at _content/Adaptive.UI/adaptive-info.js, deferred. A click outside an open help bubble presses its own (i),
   so the Info component stays the only owner of the open state. Capture phase: one closes before the next opens. */
(function () {
	'use strict';

	if (window.__adaptiveInfo) {
		return;
	}
	window.__adaptiveInfo = true;

	document.addEventListener('click', function (event) {
		var target = event.target;
		var open = document.querySelectorAll('.info-i[aria-expanded="true"]');
		for (var i = 0; i < open.length; i++) {
			var button = open[i];
			var bubble = button.closest('.info');
			if (!bubble || !(target instanceof Node) || !bubble.contains(target)) {
				button.click();
				// Closed now, so a second click in the same task does not reopen it before the render lands.
				button.setAttribute('aria-expanded', 'false');
			}
		}
	}, true);
})();
