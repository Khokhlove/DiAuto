(function () {
    var storagePrefix = 'diavto.catalog.widths.';

    function getTable() {
        return document.querySelector('.catalog-table');
    }

    function columnKey(table) {
        var headers = Array.from(table.tHead ? table.tHead.rows[0].cells : []);
        return storagePrefix + headers.map(function (cell) { return cell.textContent.trim(); }).join('|');
    }

    function readWidths(key) {
        try {
            var raw = window.localStorage.getItem(key);
            if (!raw) {
                return null;
            }
            var parsed = JSON.parse(raw);
            return Array.isArray(parsed) ? parsed : null;
        } catch (error) {
            return null;
        }
    }

    function saveWidths(key, widths) {
        try {
            window.localStorage.setItem(key, JSON.stringify(widths));
        } catch (error) {
            // localStorage может быть недоступен — ресайз продолжит работать в текущей сессии.
        }
    }

    function applyWidths(table, widths) {
        var cols = table.querySelectorAll('colgroup > col');
        var total = 0;
        widths.forEach(function (width, index) {
            var value = Math.max(56, Math.round(width));
            widths[index] = value;
            total += value;
            if (cols[index]) {
                cols[index].style.width = value + 'px';
            }
        });
        table.style.tableLayout = 'fixed';
        table.style.width = total + 'px';
        table.style.minWidth = total + 'px';
    }

    function ensureColgroup(table, count) {
        var colgroup = table.querySelector('colgroup');
        if (!colgroup) {
            colgroup = document.createElement('colgroup');
            table.insertBefore(colgroup, table.firstChild);
        }
        while (colgroup.children.length < count) {
            colgroup.appendChild(document.createElement('col'));
        }
        while (colgroup.children.length > count) {
            colgroup.removeChild(colgroup.lastElementChild);
        }
        return colgroup;
    }

    function bindHandle(table, headers, index, key, state) {
        var header = headers[index];
        if (!header || header.querySelector('.col-resizer')) {
            return;
        }

        var handle = document.createElement('span');
        handle.className = 'col-resizer';
        handle.setAttribute('role', 'separator');
        handle.setAttribute('aria-orientation', 'vertical');
        handle.title = 'Потяните, чтобы изменить ширину. Двойной клик — сбросить.';

        handle.addEventListener('pointerdown', function (event) {
            event.preventDefault();
            event.stopPropagation();

            if (!state.initialized) {
                state.widths = headers.map(function (cell) { return cell.getBoundingClientRect().width; });
                applyWidths(table, state.widths);
                state.initialized = true;
            } else {
                state.widths = headers.map(function (cell) {
                    return parseFloat(cell.style.width) || cell.getBoundingClientRect().width;
                });
            }

            var startX = event.clientX;
            var startWidth = state.widths[index];
            handle.setPointerCapture(event.pointerId);
            document.body.classList.add('col-resizing');

            function onMove(moveEvent) {
                var delta = moveEvent.clientX - startX;
                state.widths[index] = Math.max(56, startWidth + delta);
                applyWidths(table, state.widths);
            }

            function onUp() {
                document.body.classList.remove('col-resizing');
                handle.removeEventListener('pointermove', onMove);
                handle.removeEventListener('pointerup', onUp);
                handle.removeEventListener('pointercancel', onUp);
                saveWidths(key, state.widths);
            }

            handle.addEventListener('pointermove', onMove);
            handle.addEventListener('pointerup', onUp);
            handle.addEventListener('pointercancel', onUp);
        });

        handle.addEventListener('dblclick', function (event) {
            event.preventDefault();
            event.stopPropagation();
            try {
                window.localStorage.removeItem(key);
            } catch (error) {
                // ignore
            }
            table.style.tableLayout = '';
            table.style.width = '';
            table.style.minWidth = '';
            var cols = table.querySelectorAll('colgroup > col');
            cols.forEach(function (col) { col.style.width = ''; });
            state.initialized = false;
            state.widths = headers.map(function (cell) { return cell.getBoundingClientRect().width; });
        });

        header.appendChild(handle);
    }

    function init() {
        var table = getTable();
        if (!table || !table.tHead) {
            return;
        }

        var headers = Array.from(table.tHead.rows[0].cells);
        if (headers.length === 0) {
            return;
        }

        ensureColgroup(table, headers.length);

        var key = columnKey(table);
        var saved = readWidths(key);
        var state = table.__diavtoResize;
        if (!state) {
            state = { initialized: false, widths: headers.map(function (cell) { return cell.getBoundingClientRect().width; }) };
            table.__diavtoResize = state;
        }

        if (saved && saved.length === headers.length) {
            state.widths = saved.slice();
            applyWidths(table, state.widths);
            state.initialized = true;
        }

        headers.forEach(function (_, index) {
            bindHandle(table, headers, index, key, state);
        });
    }

    window.diavtoCatalogTable = { init: init };

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', init);
    } else {
        init();
    }

    document.addEventListener('enhancedload', init);
})();
