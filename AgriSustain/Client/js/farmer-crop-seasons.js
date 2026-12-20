document.addEventListener("DOMContentLoaded", () => {
  const ui = new FarmUI(),
    $ = ui.$,
    f = $("#seasonForm"),
    complete = $("#completeForm"),
    cancel = $("#cancelForm");
  let current = null,
    rows = [],
    saving = false;
  const named = (form, name) => form.elements.namedItem(name);
  function products() {
    ui.options(
      named(f, "product"),
      ui.optionsData.products,
      "productId",
      (x) => x.productName,
      "Chọn sản phẩm / cây trồng",
    );
  }
  function units(value) {
    const p = ui.optionsData.products.find((x) => x.productId === Number(ui.value(f, "product")));
    const list = [
      ...new Set(
        [
          p?.unit,
          ...(p && ["kg", "g", "tấn", "tạ", "yến"].includes(p.unit)
            ? ["kg", "g", "tấn", "tạ", "yến"]
            : []),
        ].filter(Boolean),
      ),
    ];
    const s = named(f, "unit");
    s.replaceChildren(new Option("Chọn đơn vị", ""));
    list.forEach((x) => s.add(new Option(x, x)));
    s.value = value || p?.unit || "";
  }
  const yieldFormat = new Intl.NumberFormat("vi-VN", { maximumFractionDigits: 9 });
  const yieldText = (value, unit) => yieldFormat.format(value) + " " + unit;

  function orchardOptions(selected) {
    ui.options(
      named(f, "orchard"),
      ui.optionsData.orchards || [],
      "farmOrchardId",
      (orchard) => orchard.name,
      ui.m.chooseOrchard,
    );
    const select = named(f, "orchard");
    select.add(new Option(ui.m.createOrchard, "new"), 1);
    select.value = selected ?? (ui.optionsData.orchards?.length ? "" : "new");
  }

  function sync() {
    const planned = !current || current.status === "Planned";
    for (const e of f.elements)
      if (["INPUT", "SELECT"].includes(e.tagName) && e.name !== "status") e.disabled = !planned;
    f.querySelector("[type=submit]").disabled = !planned;
    const perennial = ui.value(f, "kind") === "perennial";
    for (const [id, visible] of [
      ["orchard", perennial],
      ["newOrchardName", perennial && ui.value(f, "orchard") === "new"],
      ["cycleYear", perennial],
    ]) {
      const input = named(f, id);
      input.closest(".field").hidden = !visible;
      input.disabled = !visible || !planned;
    }
    const orchard = ui.value(f, "orchard");
    named(f, "product").disabled = !planned || (perennial && !!orchard && orchard !== "new");
    f.querySelector('label[for="plant"]').textContent = perennial
      ? "Ngày bắt đầu chăm sóc *"
      : "Ngày trồng *";
    const status = current?.status;
    for (const [id, visible, allowedFrom] of [
      ["planting", !perennial, "Planned"],
      ["growing", !perennial, "Planting"],
      ["careStart", perennial, "Planned"],
      ["harvesting", true, perennial ? "Caring" : "Growing"],
      ["postCare", perennial, "Harvesting"],
    ]) {
      const button = $("#" + id);
      button.hidden = !current || !visible;
      button.disabled = !status || status !== allowedFrom || saving || ui.busy;
    }
    complete.querySelector("[type=submit]").disabled =
      !["Harvesting", "PostHarvestCare"].includes(status) || saving || ui.busy;
    cancel.querySelector("[type=submit]").disabled =
      !current || ["Completed", "Cancelled", "Crop Failure"].includes(current.status);
  }
  function context() {
    $("#commitments").innerHTML = ui.commitments(current?.commitments || []);
    const activities = (current?.activities || [])
      .map(
        (x) =>
          /* HTML */ `<p>
            ${ui.date(x.actionDate)} · ${ui.escape(x.actionType)} ·
            ${ui.escape(x.description)}${x.correctsLogId
              ? " · " + ui.escape(ui.m.correction(x.correctsLogId))
              : ""}${x.correctionReason ? " · " + ui.escape(x.correctionReason) : ""}
          </p>`,
      )
      .join("");
    const batches = (current?.harvestBatches || [])
      .map(
        (x) =>
          `<p><a href="harvest-batches.html?id=${x.harvestBatchId}">${ui.escape(x.batchCode)}</a> · ${ui.date(x.actualHarvestDate)} · ${ui.number(x.quantity)} ${ui.escape(x.unit)}</p>`,
      )
      .join("");
    const history = (current?.orchardHistory || []).map((cycle) => `
      <tr><td>${cycle.cycleYear}</td><td>${ui.escape(ui.m.stage[cycle.status] || cycle.status)}</td>
        <td>${ui.escape(yieldText(cycle.estimatedYield, cycle.unit))}</td>
        <td>${ui.escape(yieldText(cycle.actualYield, cycle.unit))}</td></tr>`).join("");
    const yearTable = history ? `<h3>Lịch sử sản lượng theo năm</h3>
      <div class="table-wrap"><table><thead><tr>
      <th>Năm</th><th>Giai đoạn</th><th>Dự kiến</th><th>Thực tế</th>
      </tr></thead><tbody>${history}</tbody></table></div>` : "";
    $("#seasonHistory").innerHTML = /* HTML */ `<p>
        Nhật ký: ${current?.logCount || 0} hoạt động · Tổng lô đã thu hoạch:
        ${current ? ui.escape(yieldText(current.recordedHarvestYield, current.yieldUnit)) : "—"}
      </p>
      ${yearTable}${activities}${batches}${ui.history(current?.history || [])}`;
    $("#closeSeasonTitle").textContent = current
      ? `${current.seasonName} · ${ui.m.stage[current.status]}`
      : ui.m.selectRecord;
    $("#harvestSummary").textContent = current
      ? "Sản lượng được tính từ số lượng ban đầu của các lô đã ghi nhận."
      : ui.m.selectRecord;
    ui.fill(complete, {
      completion: current?.actualHarvestDate || "",
      actual: current ? yieldText(current.recordedHarvestYield, current.yieldUnit) : "—",
      batchTotal: current ? current.harvestBatches.length : "—",
    });
    ui.fill(cancel, { realized: named(complete, "actual").value, outcome: "", reason: "" });
    cancel.querySelector("input[type=file]").value = "";
    sync();
  }
  function open(record) {
    current = record;
    f.reset();
    ui.clearErrors(f);
    ui.clearErrors(complete);
    ui.clearErrors(cancel);
    products();
    orchardOptions(record?.farmOrchardId);
    ui.fill(
      f,
      record
        ? {
            name: record.seasonName,
            kind: record.cycleYear ? "perennial" : "seasonal",
            cycleYear: record.cycleYear,
            product: record.productId,
            variety: record.cropVariety,
            area: record.cultivatedArea,
            plant: record.plantingDate,
            estimate: record.estimatedHarvestDate,
            yield: record.estimatedYield,
            status: ui.m.stage[record.status],
          }
        : {
            name: "",
            kind: "seasonal",
            cycleYear: ui.optionsData.today?.slice(0, 4),
            product: "",
            variety: "",
            area: "",
            plant: "",
            estimate: "",
            yield: "",
            status: ui.m.stage.Planned,
          },
    );
    units(record?.yieldUnit);
    context();
    ui.go("form");
  }
  async function detail(id, view = "form") {
    try {
      const data = await ui.request("/" + id);
      open(data);
      ui.go(view);
    } catch (error) {
      ui.failure(error);
    }
  }
  async function load(silent = false) {
    try {
      const q = ui.filter();
      const data = await ui.request("?" + API.toQueryString(q));
      rows = data.items;
      ui.pager(data);
      ui.table(
        rows
          .map(
            (s) =>
              /* HTML */ `<tr>
                <td>
                  <strong>${ui.escape(ui.seasonName(s))}</strong><br />${ui.escape(s.productName)} ·
                  ${ui.escape(s.cropVariety)}
                </td>
                <td>${ui.number(s.cultivatedArea)} ha</td>
                <td>
                  ${s.cycleYear ? "Chăm sóc" : "Trồng"}: ${ui.date(s.plantingDate)}<br />Dự kiến: ${ui.date(s.estimatedHarvestDate)}
                </td>
                <td>
                  Ước tính ${ui.number(s.estimatedYield)} ${ui.escape(s.yieldUnit)}<br />Thực tế:
                  ${ui.escape(yieldText(s.recordedHarvestYield, s.yieldUnit))}
                </td>
                <td><span class="pill">${ui.escape(ui.m.stage[s.status] || s.status)}</span></td>
                <td>
                  <button class="btn" type="button" data-open="${s.cropSeasonId}">
                    Xem / cập nhật
                  </button>
                  <button class="btn" type="button" data-close="${s.cropSeasonId}">
                    Kết thúc / mất mùa
                  </button>
                </td>
              </tr>`,
          )
          .join(""),
        6,
      );
    } catch (error) {
      if (!silent) ui.failure(error);
    }
  }
  ui.handlers = {
    load,
    sync,
    navigate: (view) => {
      if (view === "list") {
        ui.go("list");
        load();
      } else if (view === "form") {
        if (current) ui.go(view);
        else open(null);
      } else if (current) {
        context();
        ui.go(view);
      } else ui.notice(ui.m.selectRecord, true);
    },
  };
  $("#newSeason").onclick = () => open(null);
  named(f, "kind").onchange = named(f, "orchard").onchange = () => {
    ui.clearError(named(f, "newOrchardName"));
    if (ui.value(f, "kind") !== "perennial") return sync();
    const orchard = (ui.optionsData.orchards || []).find(
      (item) => String(item.farmOrchardId) === ui.value(f, "orchard"),
    );
    if (orchard) {
      named(f, "product").value = orchard.productId;
      units();
    }
    sync();
  };
  named(f, "product").onchange = () => units();
  $("#rows").onclick = (e) => {
    const b = e.target.closest("[data-open],[data-close]");
    if (b) detail(b.dataset.open || b.dataset.close, b.dataset.close ? "close" : "form");
  };
  f.onsubmit = async (e) => {
    e.preventDefault();
    if (saving || !ui.validate(f)) return;
    if (current && current.status !== "Planned") return ui.notice(ui.m.MSG131, true);
    const perennial = ui.value(f, "kind") === "perennial";
    const orchard = perennial ? ui.value(f, "orchard") : "";
    const newOrchardName = orchard === "new" ? ui.value(f, "newOrchardName") : null;
    if (newOrchardName && ui.optionsData.orchards?.some(
      (x) => x.name.trim().toLowerCase() === newOrchardName.toLowerCase(),
    )) return ui.fieldProblem(f, "newOrchardName", ui.m.duplicateOrchard);
    const body = {
      farmOrchardId: orchard && orchard !== "new" ? Number(orchard) : null,
      newOrchardName,
      cycleYear: perennial ? Number(ui.value(f, "cycleYear")) : null,
      seasonName: ui.value(f, "name"),
      productId: Number(ui.value(f, "product")),
      cropVariety: ui.value(f, "variety"),
      cultivatedArea: Number(ui.value(f, "area")),
      plantingDate: ui.value(f, "plant"),
      estimatedHarvestDate: ui.value(f, "estimate"),
      estimatedYield: Number(ui.value(f, "yield")),
      yieldUnit: ui.value(f, "unit"),
      version: current?.version,
      _method: current ? "PUT" : "POST",
    };
    saving = true;
    const isNew = !current;
    try {
      const saved = await ui.command(current ? "/" + current.cropSeasonId : "", body, f, "plan");
      if (saved) {
        if (newOrchardName && saved.farmOrchardId) {
          const orchards = (ui.optionsData.orchards ??= []);
          if (!orchards.some((x) => x.farmOrchardId === saved.farmOrchardId)) {
            orchards.push({
              farmOrchardId: saved.farmOrchardId,
              productId: saved.productId,
              name: saved.orchardName || newOrchardName,
            });
          }
        }
        open(saved);
        await load(true);
        if (isNew) ui.go("list");
        ui.notice(saved.message);
      }
    } finally {
      saving = false;
      sync();
    }
  };
  for (const [id, next] of [
    ["planting", "Planting"],
    ["growing", "Growing"],
    ["careStart", "Caring"],
    ["postCare", "PostHarvestCare"],
    ["harvesting", "Harvesting"],
  ])
    $("#" + id).onclick = async () => {
      if (!current || saving) return;
      if (!(await ui.confirm(ui.m.confirmStage(ui.m.stage[next])))) return;
      const saved = await ui.command(
        "/" + current.cropSeasonId + "/stage",
        { nextStage: next, version: current.version },
        f,
      );
      if (saved) {
        open(saved);
        await load(true);
        ui.notice(saved.message);
      }
    };
  complete.onsubmit = async (e) => {
    e.preventDefault();
    if (!current || saving || !ui.validate(complete)) return;
    if (!(await ui.confirm(ui.m.confirmComplete))) return;
    const saved = await ui.command(
      "/" + current.cropSeasonId + "/complete",
      {
        completionDate: ui.value(complete, "completion"),
        version: current.version,
      },
      complete,
    );
    if (saved) {
      open(saved);
      await load(true);
      ui.go("close");
      ui.notice(saved.message);
    }
  };
  cancel.onsubmit = async (e) => {
    e.preventDefault();
    if (!current || saving || !ui.validate(cancel)) return;
    if (!(await ui.confirm(ui.m.confirmCancel))) return;
    saving = true;
    try {
      const proof = await ui.upload(cancel.querySelector("input[type=file]"), "season");
      const saved = await ui.command(
        "/" + current.cropSeasonId + "/cancel",
        {
          outcome: ui.value(cancel, "outcome"),
          reason: ui.value(cancel, "reason"),
          evidenceUrls: proof,
          version: current.version,
        },
        cancel,
      );
      if (saved) {
        open(saved);
        await load(true);
        ui.go("close");
        ui.notice(saved.message);
      }
    } catch (error) {
      ui.failure(error, cancel);
    } finally {
      saving = false;
      sync();
    }
  };
  ui.start(async () => {
    products();
    open(null);
    ui.go("list");
    await load();
    if (!ui.optionsData.products.length) ui.notice(ui.m.emptyProducts);
    const id = new URLSearchParams(location.search).get("id");
    if (id && /^\d+$/.test(id)) await detail(id);
  });
});
