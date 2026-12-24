// The photo of a custom exercise (SPEC 14.12): shrunk on the phone when it is picked, shown under the field, and sent
// with the rest of the form.
window.gymModule("exercise-photo", (form) => {
    "use strict";

    const input = form.querySelector('input[name="photo"]');
    const preview = form.querySelector("[data-photo-preview]");
    const image = preview.querySelector("img");
    const removed = form.querySelector('input[name="removePhoto"]');
    const submit = form.querySelector("button[type=submit]");
    let url = null;

    function show(src) {
        if (url) URL.revokeObjectURL(url);
        url = src && src.startsWith("blob:") ? src : null;
        if (src) image.src = src;
        preview.hidden = !src;
    }

    async function pick() {
        const file = input.files[0];
        if (!file) return;
        submit.disabled = true;
        try {
            const { blob } = await window.gymImage.shrink(file, {
                maxSide: 1280, quality: 0.8, maxBytes: 700 * 1024, steps: [[1280, 0.6], [960, 0.6], [640, 0.6]],
            });
            const files = new DataTransfer();
            files.items.add(new File([blob], "photo.jpg", { type: "image/jpeg" }));
            input.files = files.files;
            removed.value = "false";
            show(URL.createObjectURL(blob));
        } catch {
            input.value = "";
            window.gymToast(t("Couldn't read that picture. Try another photo."));
        } finally {
            submit.disabled = false;
        }
    }

    function remove() {
        input.value = "";
        removed.value = "true";
        show(null);
    }

    input.addEventListener("change", pick);
    form.querySelector("[data-photo-remove]").addEventListener("click", remove);
    return () => { if (url) URL.revokeObjectURL(url); };
});
