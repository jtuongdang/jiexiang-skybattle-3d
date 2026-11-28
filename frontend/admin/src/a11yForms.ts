/**
 * Modern Web Guidance utilities:
 * 1) Syncs CSS :user-invalid with aria-invalid="false"|"true", dynamically links data-error into aria-describedby
 *    ONLY while invalid, and announces field-leave errors via one page-level polite live region after 500ms.
 * 2) Provides light-dismiss coordinate fallback for <dialog closedby="any"> when closedBy is unsupported.
 * 3) Provides accessible DOM-preserving sortable table controller (Intl.Collator + moveBefore/append + single status announcer).
 */

let initialized = false;

export function initAccessibleFormValidation(): void {
  if (initialized || typeof document === 'undefined') return;
  initialized = true;

  const announcer = document.createElement('div');
  announcer.setAttribute('aria-live', 'polite');
  announcer.className = 'visually-hidden';
  document.body.append(announcer);

  let announceTimer: number | undefined;
  let announcedField: Element | null = null;
  const flagged = new WeakSet<Element>();
  const announced = new WeakSet<Element>();
  const dirtyFallback = new WeakMap<Element, { interacted: boolean; blurred: boolean }>();
  const supportsUserInvalid = typeof CSS !== 'undefined' && CSS.supports('selector(:user-invalid)');

  const linkError = (el: HTMLElement, shown: boolean) => {
    const errorId = el.dataset.error;
    if (!errorId) return;
    const ids = (el.getAttribute('aria-describedby') || '')
      .split(/\s+/)
      .filter((id) => id && id !== errorId);
    if (shown) ids.push(errorId);
    if (ids.length) el.setAttribute('aria-describedby', ids.join(' '));
    else el.removeAttribute('aria-describedby');
  };

  const spokenText = (node: Node): string => {
    const copy = node.cloneNode(true) as HTMLElement;
    copy.querySelectorAll?.('[aria-hidden="true"]').forEach((n) => n.remove());
    copy.querySelectorAll?.('[role="img"][aria-label]').forEach((n) => {
      n.replaceWith(`${n.getAttribute('aria-label')}: `);
    });
    return (copy.textContent || '').replace(/\s+/g, ' ').trim();
  };

  const announceError = (el: HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement) => {
    const errId = el.dataset.error;
    if (!errId) return;
    const errorNode = document.getElementById(errId);
    if (!errorNode) return;
    const label = el.labels?.[0] ? `${spokenText(el.labels[0])}: ` : '';
    window.clearTimeout(announceTimer);
    announcer.textContent = '';
    announcedField = el;
    announceTimer = window.setTimeout(() => {
      announcer.textContent = label + spokenText(errorNode);
    }, 500);
  };

  const syncAria = (target: EventTarget | null, announce = false) => {
    if (!(target instanceof HTMLElement)) return;
    if (!target.matches('input, select, textarea')) return;
    const field = target as HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement;

    let invalid = false;
    if (supportsUserInvalid) {
      invalid = field.matches(':user-invalid');
    } else {
      const st = dirtyFallback.get(field);
      invalid = Boolean(st?.interacted && st?.blurred && !field.validity.valid);
      field.classList.toggle('user-invalid-fallback', invalid);
    }

    if (invalid) {
      if (announce && !announced.has(field)) {
        announceError(field);
        announced.add(field);
      }
      field.setAttribute('aria-invalid', 'true');
      linkError(field, true);
      flagged.add(field);
    } else if (flagged.has(field) || field.getAttribute('aria-invalid') !== 'true') {
      field.setAttribute('aria-invalid', 'false');
      linkError(field, false);
      flagged.delete(field);
      announced.delete(field);
      if (announcedField === field) {
        window.clearTimeout(announceTimer);
        announcer.textContent = '';
      }
    }
  };

  document.querySelectorAll('input, select, textarea').forEach((el) => syncAria(el));

  document.addEventListener(
    'blur',
    (e) => {
      if (!supportsUserInvalid && e.target instanceof Element) {
        const prev = dirtyFallback.get(e.target) || { interacted: false, blurred: false };
        dirtyFallback.set(e.target, { ...prev, blurred: true });
      }
      syncAria(e.target, true);
    },
    true
  );

  document.addEventListener('input', (e) => {
    if (!supportsUserInvalid && e.target instanceof Element) {
      const prev = dirtyFallback.get(e.target) || { interacted: false, blurred: false };
      dirtyFallback.set(e.target, { ...prev, interacted: true });
    }
    syncAria(e.target, false);
  });

  document.addEventListener('change', (e) => syncAria(e.target, true), true);

  document.addEventListener(
    'invalid',
    (e) => {
      if (e.target instanceof Element) {
        announced.add(e.target);
        dirtyFallback.set(e.target, { interacted: true, blurred: true });
      }
      syncAria(e.target, false);
    },
    true
  );
}

export function attachDialogLightDismissFallback(dialog: HTMLDialogElement | null): (() => void) | undefined {
  if (!dialog || 'closedBy' in HTMLDialogElement.prototype) return undefined;

  const onClick = (event: MouseEvent) => {
    if (event.target !== dialog) return;
    const rect = dialog.getBoundingClientRect();
    const isContent =
      rect.top <= event.clientY &&
      event.clientY <= rect.top + rect.height &&
      rect.left <= event.clientX &&
      event.clientX <= rect.left + rect.width;
    if (!isContent) {
      dialog.close();
    }
  };
  dialog.addEventListener('click', onClick);
  return () => dialog.removeEventListener('click', onClick);
}

const collator = new Intl.Collator('vi', { numeric: true, sensitivity: 'base' });

export function attachSortableTable(table: HTMLTableElement | null, statusEl: HTMLElement | null): (() => void) | undefined {
  if (!table) return undefined;

  const sortBy = (button: HTMLButtonElement) => {
    const th = button.closest('th');
    const tbody = table.tBodies[0];
    if (!th || !tbody || !table.tHead) return;

    const direction = th.getAttribute('aria-sort') === 'ascending' ? 'descending' : 'ascending';
    for (const cell of Array.from(table.tHead.rows[0].cells)) {
      cell.removeAttribute('aria-sort');
    }
    th.setAttribute('aria-sort', direction);

    const colIdx = th.cellIndex;
    const dataType = th.dataset.type || 'text';
    const factor = direction === 'ascending' ? 1 : -1;

    const rows = Array.from(tbody.rows);
    const valOf = (r: HTMLTableRowElement) =>
      r.cells[colIdx]?.dataset.value ?? r.cells[colIdx]?.textContent?.trim() ?? '';

    rows.sort((a, b) => {
      const va = valOf(a);
      const vb = valOf(b);
      return factor * (dataType === 'number' ? Number(va) - Number(vb) : collator.compare(va, vb));
    });

    const moveBeforeFn = (tbody as HTMLElement & { moveBefore?: (node: Node, child: Node | null) => void }).moveBefore;
    for (const row of rows) {
      if (typeof moveBeforeFn === 'function') {
        moveBeforeFn.call(tbody, row, null);
      } else {
        tbody.append(row);
      }
    }

    if (statusEl) {
      const dirVi = direction === 'ascending' ? 'tăng dần' : 'giảm dần';
      statusEl.textContent = `Đã sắp xếp theo ${button.textContent?.trim() ?? ''}, ${dirVi}, ${rows.length} dòng.`;
    }
  };

  const onCommand = (ev: Event) => {
    const cmdEv = ev as Event & { command?: string; source?: Element };
    if (cmdEv.command === '--sort' && cmdEv.source instanceof HTMLButtonElement) {
      sortBy(cmdEv.source);
    }
  };

  table.addEventListener('command', onCommand);

  const cleanups: (() => void)[] = [() => table.removeEventListener('command', onCommand)];
  if (!('commandForElement' in HTMLButtonElement.prototype)) {
    const buttons = Array.from(table.tHead?.querySelectorAll<HTMLButtonElement>('button[command="--sort"]') ?? []);
    for (const btn of buttons) {
      const handler = () => sortBy(btn);
      btn.addEventListener('click', handler);
      cleanups.push(() => btn.removeEventListener('click', handler));
    }
  }

  return () => cleanups.forEach((fn) => fn());
}
