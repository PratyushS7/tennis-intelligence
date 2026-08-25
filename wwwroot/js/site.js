window.renderSafeCoachText = function (container, value) {
    container.replaceChildren();
    var lines = String(value || '').replace(/\r/g, '').split('\n');
    var list = null;

    function appendInline(parent, text) {
        var parts = text.split('**');
        parts.forEach(function (part, index) {
            if (!part) return;
            if (index % 2 === 1) {
                var strong = document.createElement('strong');
                strong.textContent = part;
                parent.appendChild(strong);
            } else {
                parent.appendChild(document.createTextNode(part));
            }
        });
    }

    lines.forEach(function (sourceLine) {
        var line = sourceLine.trim();
        if (!line) {
            list = null;
            container.appendChild(document.createElement('br'));
            return;
        }

        if (line === '---') {
            list = null;
            container.appendChild(document.createElement('hr'));
            return;
        }

        var heading = line.match(/^(#{1,3})\s+(.+)$/);
        if (heading) {
            list = null;
            var title = document.createElement('div');
            title.className = heading[1].length === 1 ? 'h4' : heading[1].length === 2 ? 'h5' : 'h6';
            appendInline(title, heading[2]);
            container.appendChild(title);
            return;
        }

        if (line.startsWith('- ')) {
            if (!list) {
                list = document.createElement('ul');
                list.className = 'mb-2';
                container.appendChild(list);
            }
            var item = document.createElement('li');
            appendInline(item, line.substring(2));
            list.appendChild(item);
            return;
        }

        list = null;
        var paragraph = document.createElement('div');
        appendInline(paragraph, line);
        container.appendChild(paragraph);
    });
};
