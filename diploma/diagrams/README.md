# Диаграми за дипломния проект („Plate“)

Диаграмите са във формат Mermaid (`.mmd`) и са направени по кода (`AppDbContext.cs`, `Plate.Core`, `session.js`, `queue.js`). Показват приложението към 30 ноември 2026 г. и се обновяват, след като таблиците станат окончателни.

| Файл | Тип | Къде влиза в [записката](../02-struktura-na-zapiskata.md) |
|---|---|---|
| `01-use-case.mmd` | UML Use Case | 2.4 |
| `02-architecture.mmd` | Компонентна / слоеста архитектура | 3.2 и презентацията |
| `03-class-core.mmd` | UML диаграма на класовете (`Plate.Core`) | 2.6 |
| `04-er-core.mmd` | E/R диаграма на основните таблици | 2.5 |
| `05-er-full.mmd` | Пълна E/R диаграма (всички таблици) | Приложение 1 |
| `06-sequence-offline-sync.mmd` | UML Sequence: запис при прекъсната връзка и изпращане след това | 3.3 и презентацията |

Предстои да се направят: пътят на една заявка през слоевете (1.1), съставянето на менюто (блок-схема, 2.7) и възлагането на програма от треньора (UML Sequence, 3.2).

## Експорт към SVG / PNG (за Word и PowerPoint)

SVG дава най-рязък печат в Word (може да се вмъкне директно в съвременни версии на Word / LibreOffice), а PNG с висока резолюция (`-s 3`) е безопасен вариант за всяка версия:

```sh
mkdir -p rendered
for f in *.mmd; do
  base="${f%.mmd}"
  npx -y @mermaid-js/mermaid-cli -i "$f" -o "rendered/${base}.svg" -b white
  npx -y @mermaid-js/mermaid-cli -i "$f" -o "rendered/${base}.png" -b white -s 3
done
```

Алтернативно, всеки `.mmd` файл може да се отвори и експортира през https://mermaid.live или директно да се преглежда в GitHub / VS Code.
