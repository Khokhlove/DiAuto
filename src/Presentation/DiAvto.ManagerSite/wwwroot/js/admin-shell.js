(function () {
    var storageKey = 'diavto.admin.sidebar.collapsed';

    function applyState(collapsed) {
        document.documentElement.classList.toggle('admin-sidebar-collapsed', collapsed);
        var button = document.querySelector('[data-sidebar-toggle]');
        if (button) {
            button.setAttribute('aria-expanded', String(!collapsed));
            button.setAttribute('title', collapsed ? 'Развернуть меню' : 'Свернуть меню');
            var text = button.querySelector('.admin-sidebar-toggle-text');
            if (text) {
                text.textContent = collapsed ? 'Развернуть' : 'Свернуть меню';
            }
        }
    }

    function init() {
        var collapsed = false;
        try {
            collapsed = window.localStorage.getItem(storageKey) === '1';
        } catch (error) {
            collapsed = false;
        }

        applyState(collapsed);

        var button = document.querySelector('[data-sidebar-toggle]');
        if (!button || button.dataset.bound === '1') {
            return;
        }

        button.dataset.bound = '1';
        button.addEventListener('click', function () {
            var next = !document.documentElement.classList.contains('admin-sidebar-collapsed');
            try {
                window.localStorage.setItem(storageKey, next ? '1' : '0');
            } catch (error) {
                // Приватный режим может запрещать localStorage — меню всё равно переключится.
            }
            applyState(next);
        });
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', init);
    } else {
        init();
    }

    document.addEventListener('enhancedload', init);
})();
