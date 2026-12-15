# AuroraRMG v1.13.0

[Скачать / Download · Windows x64](https://github.com/sany86russ/AuroraRMG/releases/download/v1.13.0/AuroraRMG.exe) · [Русский](#русский) · [English](#english) · [Full changelog](https://github.com/sany86russ/AuroraRMG/compare/v1.12.1...v1.13.0)

## Русский

В **Простом режиме** можно сразу сравнить 16 вариантов карты. Выберите тот, где у игроков сопоставимые пути к городам, и сохраните его без повторной генерации. Для новых карт в профиле Olden Era 0.82.10 по умолчанию используется **Aurora 3**.

### 🧭 Генерация карт

- Темп партии теперь сохраняет выбранную форму карты. При обычном темпе соперников разделяет минимум одна нейтральная зона, при исследовании — две. Можно выбрать **«Общую сеть»**, где стартовые пути выходят к соседним зонам нейтрального кольца.
- Генератор проверяет кратчайшие пути после каждого дополнительного портала. Если переход слишком сближает соперников, порталов будет меньше. Союзники по-прежнему могут стартовать рядом.
- Простой режим учитывает место для командных территорий, коридоров и общей арены. Если зонам тесно, генератор увеличит карту. В «Дорожках» с равными стартами у каждого игрока по умолчанию есть город на одинаковом расстоянии от старта.
- Частота ресурсов **100%** теперь даёт полный базовый бюджет. При ограничении числа городов в одной зоне остальные города сохраняют свои места. Удержание города учитывает доступ к цели по итоговым переходам и порталам.

### 🎲 Сравнение сидов

- В главном окне можно сразу менять богатство, опасность и темп партии. Сводка показывает число зон, нейтральных городов и переходов.
- **«Сравнить сиды»** проверяет исходный вариант и 15 альтернатив. Оставьте варианты того же размера или с той же схемой и сравните их на превью. В списке видны только варианты, прошедшие проверку экспорта.
- Для каждого игрока показаны расстояние до цели и наименьшая суммарная охрана на пути. Короткий путь может оказаться дороже обходного. При удержании города доступ к цели влияет на оценку баланса.
- Командные карты сортируются по меньшей из двух оценок баланса — между игроками и между командами. В одиночной игре варианты остаются по порядку. Закрытие окна без выбора сохраняет текущую карту.

[Посмотреть сравнение сидов](https://github.com/sany86russ/AuroraRMG/blob/v1.13.0/docs/ui-seed-comparison.png)

### 🛠 Проверка и восстановление

- Откройте **«Карта и инструменты → Проверка и восстановление»**. Проверьте папку установленной игры или отдельные `.rmg.json`. Выберите файл, чтобы увидеть исходные замечания и предложенные изменения.
- Инструмент исправляет однозначные ошибки в связях, дорогах, ориентирах и привязках объектов. Обычный город со ссылкой на игрока больше не считается вторым стартом и не получает бонус малой команды.
- Назначение столиц, исправление целей, выбор пулов и ограничение до 10 героев включаются отдельно. Эти изменения могут повлиять на партию. Для **Jebus Cross F x4** можно восстановить пропущенные лимиты из **Jebus Cross Classic**, если параметры зон совпадают.
- Сохраните один вариант или отфильтрованный список в ZIP. В архив попадают только исправленные копии, прошедшие повторную проверку. Технические правки и изменения игровых правил разделены по папкам, рядом лежит отчёт. Исходные файлы остаются на месте.

[Посмотреть окно восстановления](https://github.com/sany86russ/AuroraRMG/blob/v1.13.0/docs/ui-template-repair.png)

### 💾 Настройки и совместимость

- Обновлены [53 готовых шаблона](https://github.com/sany86russ/AuroraRMG/tree/v1.13.0/ReadyMaps). В меню осталось 43 пресета Legacy. Сохранённые настройки Aurora 2 и старые файлы без номера алгоритма используют прежний алгоритм.
- При расчёте начального лимита героев учитываются все стартовые города игрока. Редактор заранее показывает конфликт лимита с приростом за город. Режим одного героя игнорирует скрытые настройки лимита.
- При сохранении файла скрытые параметры больше не сбрасываются. В пакете для обмена указан алгоритм, с которым создан шаблон. Сид шаблона и игровой сид остаются отдельными значениями.

Для повторения варианта сохраните настройки `.oetgs`. Окончательную геометрию карты строит игра. Проверка файлов не гарантирует прохождение партии.

[Руководство](https://github.com/sany86russ/AuroraRMG/blob/v1.13.0/README.md) · [Сообщить об ошибке](https://github.com/sany86russ/AuroraRMG/issues/new?template=aurorarmg-bug.yml)

---

## English

In **Simple mode**, compare 16 map candidates, pick one with similar routes to towns for each player and save that exact template. **Aurora 3** is the default for new maps using the Olden Era 0.82.10 profile.

### 🧭 Map generation

- The selected pace now keeps your map layout. Balanced pace reserves at least one neutral zone between opponents, and Exploration reserves two. The **Shared web** layout connects starting paths to adjacent zones on a neutral ring.
- The generator checks the shortest paths after each additional portal. It may add fewer portals if a shortcut would bring opponents too close. Allies can still start next to each other.
- Simple mode reserves room for team territories, lanes and a shared arena. It increases map size when zones need more space. In Lanes with equal starts, every player gets a town at the same distance by default.
- **100%** resource density now uses the full base budget. A per-zone town cap keeps other towns in place. City Hold accounts for access to the target through the final crossings and portals.

### 🎲 Compare seeds

- Change richness, challenge and pace directly in the main window. The summary shows zone, neutral town and crossing counts.
- **Compare seeds** checks the original and 15 alternatives. Filter by size or layout and review each preview. Only candidates that pass export checks appear.
- See how many crossings each player needs to reach the objective and how much guard strength they face on the least guarded route. A detour can cost less. Access to the City Hold target now affects the balance score.
- Team maps rank by the lower of the player and team scores. Solo maps stay in seed order. Close the window without choosing to keep your current map.

[View seed comparison](https://github.com/sany86russ/AuroraRMG/blob/v1.13.0/docs/ui-seed-comparison-en.png)

### 🛠 Check and repair templates

- Open **Map and tools → Check and repair templates**. Scan the installed game folder or select individual `.rmg.json` files. Choose a file to see the original findings and suggested changes.
- The tool resolves unambiguous errors in links, roads, orientation and object placement. An ordinary town with a player reference no longer counts as a second start or receives the smaller team's bonus.
- Changes to capitals, objectives, pools and the optional 10-hero cap are opt-in because they can affect gameplay. For **Jebus Cross F x4**, you can restore missing limits from **Jebus Cross Classic** when the zone settings match.
- Save one candidate or the filtered list to ZIP. Only repaired copies that pass a second check are included. Separate folders distinguish structural changes from changes to rules or content. The ZIP includes a report. Originals stay untouched.

[View the repair window](https://github.com/sany86russ/AuroraRMG/blob/v1.13.0/docs/ui-template-repair-en.png)

### 💾 Settings and compatibility

- Refreshed all [53 ready-made templates](https://github.com/sany86russ/AuroraRMG/tree/v1.13.0/ReadyMaps). The 43 Legacy presets remain available. Saved Aurora 2 settings and older files without an algorithm number keep the previous algorithm.
- Starting hero capacity accounts for all towns the player owns at the start. The editor flags any conflict between the combined town bonus and the starting limit before generation. Single-hero mode ignores hidden limit settings.
- Saving settings preserves hidden options. Shared packages identify the algorithm that produced the template and keep the template seed separate from the in-game seed.

Save your `.oetgs` settings to reproduce a candidate. The game places the terrain and objects. File checks cannot guarantee a playable match.

[User guide](https://github.com/sany86russ/AuroraRMG/blob/v1.13.0/README.en.md) · [Report an issue](https://github.com/sany86russ/AuroraRMG/issues/new?template=aurorarmg-bug.yml)
