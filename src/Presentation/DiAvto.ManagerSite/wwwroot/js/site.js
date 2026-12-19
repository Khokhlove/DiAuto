(function () {
    "use strict";

    window.diavtoCopyText = function (text) {
        if (navigator.clipboard && window.isSecureContext) {
            return navigator.clipboard.writeText(text);
        }

        return new Promise(function (resolve, reject) {
            try {
                const textarea = document.createElement("textarea");
                textarea.value = text;
                textarea.setAttribute("readonly", "");
                textarea.style.position = "fixed";
                textarea.style.opacity = "0";
                document.body.appendChild(textarea);
                textarea.select();
                const copied = document.execCommand("copy");
                document.body.removeChild(textarea);

                if (copied) {
                    resolve();
                } else {
                    reject(new Error("copy failed"));
                }
            } catch (error) {
                reject(error);
            }
        });
    };

    const navToggle = document.querySelector("[data-nav-toggle]");
    const nav = document.getElementById("siteNav");

    if (navToggle && nav) {
        navToggle.addEventListener("click", function () {
            nav.classList.toggle("open");
        });

        nav.querySelectorAll("a").forEach(function (link) {
            link.addEventListener("click", function () {
                nav.classList.remove("open");
            });
        });
    }

    let galleryImages = [];
    let galleryIndex = 0;

    function collectGalleryImages() {
        const sources = [];
        document.querySelectorAll(".photo-grid img, .gallery-thumb img").forEach(function (img) {
            if (img.src && sources.indexOf(img.src) === -1) {
                sources.push(img.src);
            }
        });

        if (sources.length === 0) {
            const mainImage = document.getElementById("mainCarImage");
            if (mainImage && mainImage.src) {
                sources.push(mainImage.src);
            }
        }

        return sources;
    }

    function renderGallery() {
        const lightbox = document.getElementById("carLightbox");
        const image = document.getElementById("lightboxImage");
        const counter = document.getElementById("lightboxCounter");
        if (!lightbox || !image || galleryImages.length === 0) {
            return;
        }

        if (galleryIndex < 0) galleryIndex = galleryImages.length - 1;
        if (galleryIndex >= galleryImages.length) galleryIndex = 0;

        image.src = galleryImages[galleryIndex];
        if (counter) {
            counter.textContent = (galleryIndex + 1) + " / " + galleryImages.length;
        }
    }

    function openGallery(src) {
        const lightbox = document.getElementById("carLightbox");
        const mainImage = document.getElementById("mainCarImage");
        if (!lightbox) {
            return;
        }

        galleryImages = collectGalleryImages();
        const target = src || (mainImage ? mainImage.src : "");
        galleryIndex = Math.max(0, galleryImages.indexOf(target));
        renderGallery();
        lightbox.hidden = false;
        document.body.style.overflow = "hidden";
    }

    function closeGallery() {
        const lightbox = document.getElementById("carLightbox");
        if (lightbox) {
            lightbox.hidden = true;
        }
        document.body.style.overflow = "";
    }

    // Делегирование нужно, чтобы галерея работала и после Blazor-навигации,
    // когда элементы страницы заменяются без перезагрузки site.js.
    document.addEventListener("click", function (event) {
        const openButton = event.target.closest("[data-gallery-open]");
        if (openButton) {
            event.preventDefault();
            openGallery(openButton.getAttribute("data-src") || "");
            return;
        }

        const thumb = event.target.closest("[data-gallery-thumb]");
        if (thumb) {
            event.preventDefault();
            const mainImage = document.getElementById("mainCarImage");
            const src = thumb.getAttribute("data-src");
            if (mainImage && src) {
                mainImage.src = src;
                document.querySelectorAll("[data-gallery-thumb]").forEach(function (item) {
                    item.classList.remove("active");
                });
                thumb.classList.add("active");
            }
            return;
        }

        if (event.target.closest("[data-lightbox-close]")) {
            closeGallery();
            return;
        }

        if (event.target.closest("[data-lightbox-prev]")) {
            galleryIndex--;
            renderGallery();
            return;
        }

        if (event.target.closest("[data-lightbox-next]")) {
            galleryIndex++;
            renderGallery();
            return;
        }

        const lightbox = document.getElementById("carLightbox");
        if (lightbox && event.target === lightbox) {
            closeGallery();
        }
    });

    document.addEventListener("keydown", function (event) {
        const lightbox = document.getElementById("carLightbox");
        if (!lightbox || lightbox.hidden) {
            return;
        }

        if (event.key === "Escape") closeGallery();
        if (event.key === "ArrowLeft") { galleryIndex--; renderGallery(); }
        if (event.key === "ArrowRight") { galleryIndex++; renderGallery(); }
    });

    document.querySelectorAll(".alert-success").forEach(function (alert) {
        window.setTimeout(function () {
            alert.style.transition = "opacity .4s ease, transform .4s ease";
            alert.style.opacity = "0";
            alert.style.transform = "translateY(-4px)";
            window.setTimeout(function () { alert.remove(); }, 450);
        }, 6000);
    });

    function openActiveAdminGroup() {
        const activeLink = document.querySelector(".admin-nav .admin-nav-link.active");
        if (!activeLink) {
            return;
        }

        const group = activeLink.closest(".admin-nav-group");
        if (group && !group.open) {
            group.open = true;
        }
    }

    document.addEventListener("DOMContentLoaded", openActiveAdminGroup);
    document.addEventListener("enhancedload", openActiveAdminGroup);

    if (document.readyState !== "loading") {
        window.setTimeout(openActiveAdminGroup, 0);
    }
})();
