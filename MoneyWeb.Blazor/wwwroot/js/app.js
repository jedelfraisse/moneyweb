// Help markers (PageInfoPopover): (i) info, (!) important, (?) question. Opens on click and stays open so its
// "More help" link can be clicked; closes on a click elsewhere, on Escape, or when another one opens.
window.initPopover = function (el, title, content, helpUrl) {
    if (!el) return;
    var existing = bootstrap.Popover.getInstance(el);
    if (existing) existing.dispose();

    // Built as elements, not an HTML string, so the text is never treated as markup.
    var body = document.createElement('div');
    body.textContent = content;
    if (helpUrl) {
        var more = document.createElement('a');
        more.href = helpUrl;
        more.className = 'd-inline-block mt-2';
        more.textContent = 'More help →';
        body.appendChild(document.createElement('br'));
        body.appendChild(more);
    }

    new bootstrap.Popover(el, {
        title: title,
        content: body,
        html: true,
        trigger: 'click',
        placement: 'right'
    });
    el.addEventListener('show.bs.popover', function () {
        document.querySelectorAll('.page-info-btn').forEach(function (other) {
            if (other !== el) bootstrap.Popover.getInstance(other)?.hide();
        });
    });
};

document.addEventListener('click', function (e) {
    if (e.target.closest('.page-info-btn, .popover')) return;
    document.querySelectorAll('.page-info-btn').forEach(function (btn) { bootstrap.Popover.getInstance(btn)?.hide(); });
});
document.addEventListener('keydown', function (e) {
    if (e.key !== 'Escape') return;
    document.querySelectorAll('.page-info-btn').forEach(function (btn) { bootstrap.Popover.getInstance(btn)?.hide(); });
});
