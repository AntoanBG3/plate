# Диаграми за дипломния проект („Plate“)

Всички диаграми са извлечени директно от актуалната кодова база (`AppDbContext.cs`, `Plate.Core`, `session.js`, `queue.js`) във формат Mermaid (`.mmd`).

| Файл | Тип | Къде влиза в записката |
|---|---|---|
| `01-use-case.mmd` | UML Use Case | Глава 1 (раздел 1.2) |
| `02-architecture.mmd` | Компонентна / слоеста архитектура | Глава 2 (раздел 2.2) и презентация |
| `03-class-core.mmd` | UML Клас диаграма (`Plate.Core`) | Глава 2 (раздел 2.2) |
| `04-er-core.mmd` | Основна ER диаграма (18 основни таблици) | Глава 2 (раздел 2.3) |
| `05-er-full.mmd` | Пълна ER диаграма (всички 35 домейнови таблици + `AspNetUsers`) | Приложение 1 |
| `06-sequence-offline-sync.mmd` | UML Sequence (офлайн опашка и идемпотентна синхронизация) | Глава 3 (раздел 3.2) и презентация |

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
