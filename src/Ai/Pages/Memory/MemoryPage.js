// "Was ich über dich weiß": the switch sends its form when it moves (without script the form's own button does, PAGE-01). No build step, no library (CODE-06).

const form = document.querySelector('main form[action="/memory"] input[name=use]')?.form;
if (form) {
  const save = form.querySelector('.memory-use-save');
  if (save) save.hidden = true;
  form.addEventListener('change', (event) => {
    if (event.target instanceof HTMLInputElement && event.target.name === 'use') form.requestSubmit();
  });
}
