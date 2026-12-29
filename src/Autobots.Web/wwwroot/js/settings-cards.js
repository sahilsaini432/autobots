document.addEventListener("invalid", (event) => {
    const card = event.target.closest(".settings-card");
    if (card) card.open = true;
}, true);
