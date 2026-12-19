(function () {
    "use strict";

    let bound = false;

    function update() {
        const header = document.querySelector(".site-header");
        if (!header) {
            return;
        }

        header.classList.toggle("scrolled", window.scrollY > 24);
    }

    window.diavtoHeaderScroll = function () {
        if (!bound) {
            bound = true;
            window.addEventListener("scroll", update, { passive: true });
        }

        update();
    };

    // На iPhone открывает системное меню «Поделиться» (там есть «Сохранить изображение»),
    // в остальных браузерах скачивает файл напрямую.
    window.diavtoSavePhoto = async function (url, fileName) {
        try {
            const response = await fetch(url, { credentials: "same-origin" });
            if (!response.ok) {
                throw new Error("download failed: " + response.status);
            }

            const blob = await response.blob();
            const type = blob.type && blob.type.startsWith("image/") ? blob.type : "image/jpeg";
            const file = new File([blob], fileName || "photo.jpg", { type: type });

            if (navigator.canShare && navigator.canShare({ files: [file] })) {
                await navigator.share({ files: [file], title: "Фото автомобиля" });
                return "shared";
            }
        } catch (error) {
            if (error && error.name === "AbortError") {
                return "cancelled";
            }
            // Переходим к обычному скачиванию файла.
        }

        window.location.href = url;
        return "downloaded";
    };
})();
