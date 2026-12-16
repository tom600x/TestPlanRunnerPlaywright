document.querySelectorAll("[data-submit]").forEach(select => {
    select.addEventListener("change", () => {
        if (select.value) select.form.requestSubmit();
    });
});
document.querySelectorAll("input[data-combobox-value]").forEach(input => {
    const valueInput = document.getElementById(input.dataset.comboboxValue);
    const list = document.getElementById(input.getAttribute("list"));
    if (!valueInput || !list) return;
    const resolveSelection = () => {
        const match = [...list.options].find(option =>
            option.value.toLocaleLowerCase() === input.value.trim().toLocaleLowerCase());
        valueInput.value = match?.dataset.id ?? "";
        input.setCustomValidity(match ? "" : "Choose an item from the list.");
        return Boolean(match);
    };
    input.addEventListener("input", resolveSelection);
    input.addEventListener("change", () => {
        if (resolveSelection()) input.form.requestSubmit();
    });
    input.addEventListener("invalid", () => resolveSelection());
    resolveSelection();
});
document.querySelectorAll("[data-clear-for]").forEach(button => {
    button.addEventListener("click", () => {
        const input = document.getElementById(button.dataset.clearFor);
        const valueInput = document.getElementById(input?.dataset.comboboxValue);
        if (!input || !valueInput) return;
        input.value = "";
        valueInput.value = "";
        input.setCustomValidity("");
        const projectId = input.form.querySelector('input[name="projectId"]')?.value;
        const planId = input.dataset.clearTarget === "suite"
            ? input.form.querySelector('input[name="planId"]')?.value
            : "";
        const parameters = new URLSearchParams();
        if (projectId) parameters.set("projectId", projectId);
        if (planId) parameters.set("planId", planId);
        window.location.assign(`${window.location.pathname}?${parameters}`);
        input.focus();
    });
});
const cases = [...document.querySelectorAll('input[name="TestCaseIds"]')];
const all = document.querySelector("#select-all");
const count = document.querySelector("#selection-count");
const review = document.querySelector("#review-run");
const pipeline = document.querySelector("#pipelineId");
function updateSelection() {
    const selected = cases.filter(input => input.checked).length;
    if (count) count.textContent = `${selected} selected`;
    if (review) review.disabled =
        selected === 0 || selected > 200 || !pipeline?.value;
    if (all) {
        all.checked = selected > 0 && selected === cases.length;
        all.indeterminate = selected > 0 && selected < cases.length;
    }
}
all?.addEventListener("change", () => {
    cases.forEach(input => { input.checked = all.checked; });
    updateSelection();
});
cases.forEach(input => input.addEventListener("change", updateSelection));
updateSelection();
document.querySelector("[data-queue]")?.addEventListener("submit", event => {
    const button = event.target.querySelector("button[type=submit]");
    button.disabled = true;
    button.textContent = "Queueing...";
});
