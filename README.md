# Plate
<!-- Превод на README.md от main към комит a115cf3. Как се обновява: diploma/README.md, „Вливане на промените от main“ -->
Дневник за тренировки и хранене, който работи на собствен сървър и се инсталира на телефона като уеб приложение. Подсказва кога да се вдигне тежестта, разпознава храната от обикновен текст и приспособява калорийните цели към реалния напредък.

[![Проверки](https://github.com/AntoanBG3/plate/actions/workflows/ci.yml/badge.svg?branch=diploma)](https://github.com/AntoanBG3/plate/actions/workflows/ci.yml?query=branch%3Adiploma)
[![Лиценз: MIT](https://img.shields.io/badge/license-MIT-blue)](LICENSE)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)

> Това е клонът `diploma`, версията на Plate за дипломната защита. Заданието, указанията за работа и сценарият за демонстрацията са в папка [diploma/](diploma/README.md). Приложението с готови примерни данни се пуска с `bash tools/demo/run.sh`.

Plate събира тренировките и храненето в едно приложение на ASP.NET Core и PostgreSQL, направено да се ползва с една ръка на iPhone. Хранителните цели стъпват на научни изследвания, а поддържащите калории се преизчисляват всяка седмица според реалната тенденция на теглото. При слаб обхват в залата тренировката не се губи: сериите първо се записват в опашка на телефона и се изпращат, когато връзката се върне. Храна се въвежда с обикновен текст на български или английски (написан или продиктуван), с баркод, със снимка на етикета, от рецепта или от запазено ястие. Данните на всеки акаунт са отделени с филтри на ниво заявки към базата, няма публична регистрация, нищо не се зарежда от външни CDN и всичко може да се изтегли като CSV.

Пълната продуктова и техническа спецификация е в [SPEC.md](SPEC.md).

---

## Възможности

- **Дневник на тренировките:** Готови начални планове за 2, 3 и 4 дни в седмицата (с предложение според възрастта), шаблони и свободни тренировки, 93 предварително заредени упражнения и възможност за собствени. Сериите се редактират на място. Предложенията следват двойната прогресия, а при упражнение, което се прави за първи път, има ориентир за тежестта. При повторение на шаблон се вижда бележката от миналата тренировка, а всяко упражнение може да има своя бележка и свое тегло на лоста. Има калкулатор за дискове и таймер за почивка, при който екранът не изгасва. Времето по подразбиране се задава в **Настройки → Тренировки** (от 0 до 1800 секунди) и може да е различно за отделен шаблон. Сериите, записани без връзка, чакат в опашка, отделна за всеки акаунт, така че нито се губят, нито се дублират.
- **Анализ на тренировките:** История на прогнозния максимум (1ПМ, по формулата на Епли) за всяко упражнение, обобщение след тренировка с новите рекорди и седмичен брой работни серии по мускулни групи (основни и второстепенни) с оцветена ориентировъчна зона от 10 до 20 серии.
- **Дневник на храненето:** Пет начина за въвеждане, събрани в раздели на един екран:
  - **Текст:** Свободен текст на български или английски, който се разчита през OpenRouter (без ключ го прави вграден резервен парсър), а разпознатите храни се търсят в локалните бази и сред обичайните храни на потребителя. По желание точната храна се избира от отделен модел в OpenRouter, а за храните без съвпадение друг модел оценява стойностите. Преди записване всичко може да се прегледа и поправи. Вместо писане може да се диктува с микрофона в ъгъла на полето, през модел за разпознаване на реч от OpenRouter: бутонът за спиране оставя думите в полето за проверка, а бутонът за изпращане ги разчита веднага.
  - **Баркод:** Скенер за баркодове (EAN-13, EAN-8, UPC-A, UPC-E), който работи в самия браузър с WASM модул от собствения сървър. Може да чете и от снимка. Продуктът се търси в Open Food Facts API v3, резултатът се пази за всички, а с „Добави и сканирай още“ се въвеждат няколко продукта подред.
  - **Етикет:** До три снимки на етикета с хранителните стойности, които се разчитат от модел за разпознаване на изображения, или стойности, въведени на ръка (на 100 г или на 100 мл). По желание продуктът се споделя с другите потребители чрез баркода си.
  - **Търсене:** Резултатите излизат още при въвеждането и обхващат собствените храни, споделените храни и USDA FoodData Central, а при поискване и Open Food Facts. Българските храни се намират и когато името им се изпише на латиница, а храните на бройка имат тегло по подразбиране. Могат да се изберат няколко храни и да се запишат наведнъж.
  - **Скорошни, запазени ястия и рецепти:** Скорошни храни според храненето (закуска, обяд, вечеря), запазени ястия, които се добавят с едно докосване и преизчисляват макросите си веднага при промяна на количеството, и лични рецепти от много съставки, чиито стойности се смятат по теглото след готвене.
- **Адаптивни цели и макроси:** Тенденция на теглото с експоненциална пълзяща средна (EMA) и седмична оценка на поддържащите калории по записаните данни. Докато се съберат данни за около три седмици, се използват уравненията на NASEM 2023 за възрастни. Калорийните цели за отслабване, поддържане и качване на маса имат защитна долна граница, а диапазоните за макросите зависят от възрастта и BMI (минимум и цел за протеина, долна и горна граница за мазнините, въглехидрати, фибри, наситени мазнини, протеин на хранене). При отслабване приложението следи темпото и протеина и предлага двуседмична почивка от диетата. Целите се пазят за всеки ден поотделно, затова промяна в профила никога не пренаписва миналите дни.
- **Начална настройка и седмично обобщение:** При първото влизане чат с AI събира нужното за целите (вместо него може да се попълни обикновен формуляр), а в понеделник по желание се появява обобщение на изминалата седмица, написано по данните на потребителя.
- **Два езика и дизайн за телефон:** Целият интерфейс е на български и английски (на „ти“, с десетична точка, като се приема и запетая), с тъмна, светла и системна тема. Освен с парола се влиза и с ключ за достъп (Face ID / Touch ID). Изтритото може да се върне с „Отмени“, формулярите за храна не създават дубликати при повторно изпращане, а всички данни от акаунта се изтеглят като ZIP с CSV файлове.
- **Администрация и обратна връзка:** Сигнали от потребителите с екранни снимки и данни за контекста, автоматично записване на грешките на сървъра и в браузъра, известия в Telegram, новини в „Какво ново“, команден интерфейс (CLI) през SSH и уеб администрация на `/admin`, която се отключва с ключ за достъп и стои зад Cloudflare Access.

---

## Архитектура и технологии

| Слой | Технология |
|---|---|
| Платформа | .NET 10 (LTS), ASP.NET Core MVC + Razor изгледи |
| Потребителски интерфейс | Обикновен CSS (`tokens.css`, `app.css`), модули на чист JavaScript, htmx 2.0.x, Chart.js 4.5, `barcode-detector` (ZXing-C++ WASM), шрифт Fira Sans от собствения сървър. Без CDN и без стъпка за изграждане с Node. |
| База данни | PostgreSQL 18 с `pg_trgm`, EF Core + Npgsql |
| Удостоверяване | ASP.NET Core Identity (пароли и ключове за достъп по стандарта WebAuthn), бисквитка `__Host-` за 30 дни, която се подновява при употреба, заключване след грешни опити, ограничения на заявките по IP адрес и по потребител |
| AI (по желание) | OpenRouter API (типизиран `HttpClient`) за разчитане, съпоставяне, именуване и оценка на храни, чат за настройка, седмично обобщение, четене на етикети и гласово въвеждане; без зададен ключ се използва вградено резервно решение |
| Данни за храните | Локална извадка от USDA FoodData Central, Open Food Facts API v3, подбрани български храни, по желание локален CSV файл с ястия |
| Тестове | xUnit + FluentAssertions, Testcontainers (`postgres:18`), Playwright (Chromium и WebKit), вграденият в Node.js инструмент за тестове |

### Структура на хранилището

```text
Plate.slnx
src/
  Plate.Core/            Класове на предметната област, изброени типове и чисти изчисления (без зависимости от EF, HTTP и ASP.NET)
  Plate.Web/             MVC контролери, Razor изгледи, услуги за отделните функционалности, EF миграции, начални данни, команди, статични файлове, PWA
tests/
  Plate.Core.Tests/      Компонентни тестове на всички изчисления и правила
  Plate.Web.Tests/       Интеграционни тестове с PostgreSQL чрез Testcontainers, вкл. за изолацията между потребителите и за преводите
  Plate.E2E.Tests/       Тестове в браузър с Playwright (Chromium и WebKit при ширина 390 px и 320 px)
  js/                    Тестове с Node.js за клиентските скриптове, service worker-а, скенера, внедряването, преводите и началните данни
docker/                  Dockerfile, compose файлове (продукция, изграждане от кода, база за разработка, локално пускане) и .env.example
tools/                   Проверки, внедряване, бърз тест на образа, пробно възстановяване, чистене на дъмпове, данни за храните, сравнителни тестове, измервания на скоростта, демо данни
docs/                    Ръководство за обработка на обратната връзка, одити, бележки за производителността, планове и дневници от ръчно тестване
diploma/                 Дипломният проект: задание, указания за клона, сценарий за демонстрацията, диаграми и план на записката
design-samples/          Статични прототипи на дизайна и скриптове за екранни снимки (само за разработка, не влизат в Docker образа)
```

---

## Локална разработка

### Какво е нужно

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (версията е зададена в [global.json](global.json))
- Node.js 24 или по-нова версия (за тестовете на JavaScript и помощните скриптове за храни и преводи)
- Docker Desktop (за локалната база PostgreSQL и за интеграционните и браузърните тестове, които ползват Testcontainers)

### Пускане на приложението

```sh
dotnet tool restore                                       # инсталира dotnet-ef от dotnet-tools.json
docker compose -f docker/docker-compose.dev.yml up -d db  # PostgreSQL 18 на 127.0.0.1:5432
dotnet run --project src/Plate.Web                        # http://localhost:5130 (при старт прилага миграциите и зарежда началните данни)
```

Локален акаунт се създава със следната команда. Тя пита за парола от поне 12 знака или я чете от стандартния вход:

```sh
dotnet run --project src/Plate.Web -- create-user --email alex@example.test --name Alex
```

Продукционният Docker образ може да се изгради и пусне локално на `http://localhost:8088`, без Cloudflare и без HTTPS:

```sh
cp docker/.env.example docker/.env   # попълва се POSTGRES_PASSWORD
mkdir -p keys data
docker compose -f docker/docker-compose.yml -f docker/docker-compose.build.yml -f docker/docker-compose.local.yml up -d --build
```

(За да се пусне готовият образ `ghcr.io/antoanbg3/plate:main`, вместо да се изгражда локално, `-f docker/docker-compose.build.yml` и `--build` се пропускат.)

### Тестове и проверки

Всички проверки наведнъж (тестовете на JavaScript, възстановяване на пакетите, Release компилация, при която предупрежденията се третират като грешки, тестовете на Core и Web и браузърните тестове с Playwright):

```sh
bash tools/check.sh
```

По време на работа се пускат и поотделно:

```sh
node --test tests/js/*.test.cjs
dotnet test tests/Plate.Core.Tests
dotnet test tests/Plate.Web.Tests
dotnet test tests/Plate.Web.Tests --filter "FullyQualifiedName~FeedbackTests"
dotnet test tests/Plate.E2E.Tests
```

За тестовата среда:

- `Plate.Web.Tests` и `Plate.E2E.Tests` изискват работещ Docker Desktop. Всеки тестов клас получава собствена база `postgres:18` чрез Testcontainers. Ако изтеглянето от Docker Hub се провали с „authentication required“, еднократно се изпълнява `docker pull testcontainers/ryuk:0.14.0`.
- `tests/Plate.E2E.Tests` управлява Chromium и WebKit (най-близкия до Safari на iOS) при ширина 390 px и 320 px, с `Auth:HostCookies=false` по обикновен HTTP. При първото пускане се изтеглят браузърите на Playwright.
- GitHub Actions изпълнява два работни процеса:
  - [.github/workflows/ci.yml](.github/workflows/ci.yml) (`Checks`): пуска `tools/check.sh`, разделен между три runner-а (JavaScript, Core и половината тестове на Web; другата половина; браузърните тестове), проверява с `shellcheck` всеки `.sh` скрипт в хранилището, изгражда Docker образа и го изпробва с `tools/smoke-image.sh` върху празна база PostgreSQL 18 и с ограниченията на продукционния контейнер. При качване в `main` публикува същия тестван образ като `ghcr.io/antoanbg3/plate:main` и `ghcr.io/antoanbg3/plate:sha-<7 знака>` и автоматично го внедрява през собствения runner на `wizard`: с `pg_dump` преди това, проверка на работещата версия и автоматично връщане назад при проблем. Връщане към стар образ или повторно внедряване се пуска и ръчно, с `workflow_dispatch` и `image_tag`.
  - [.github/workflows/dependencies.yml](.github/workflows/dependencies.yml) (`Dependencies`): проверява преките и транзитивните NuGet пакети за известни уязвимости всеки понеделник и при промяна на проектните файлове. Не е условие за внедряване, за да не го спира уязвимост, която няма общо с промяната. Обикновеният `dotnet build` и изграждането на Docker образа обаче спират при уязвимост с висока или критична степен (`NU1903`, `NU1904`).
- Нова миграция на EF Core се добавя така:

```sh
dotnet ef migrations add <Name> --project src/Plate.Web --output-dir Data/Migrations
```

---

## Конфигурация

Продукционните настройки идват от променливите на средата в `docker/.env` (вж. [docker/.env.example](docker/.env.example)) и от [docker/docker-compose.yml](docker/docker-compose.yml).

| Променлива | Задължителна | По подразбиране | За какво служи |
|---|---|---|---|
| `POSTGRES_DB` | Да | `gym` | Име на базата в PostgreSQL |
| `POSTGRES_USER` | Да | `gym` | Име на ролята в PostgreSQL |
| `POSTGRES_PASSWORD` | Да | — | Парола за базата (`openssl rand -base64 32 \| tr -d '/+='`) |
| `OPENROUTER_API_KEY` | Не | — | Ключ за OpenRouter за AI задачите; ключ, записан в `/admin/ai`, има предимство. Без ключ храната се разчита от вградения резервен парсър, а останалите AI функции са изключени. |
| `OPENROUTER_MODEL` | Не | `openai/gpt-6-luna` | Модел за разчитане на храна, докато не се избере друг в `/admin/ai` или от командния ред |
| `OFF_CONTACT_EMAIL` | Препоръчителна | — | Адрес за контакт, който се изпраща в `User-Agent` към Open Food Facts API v3 |
| `CSP_ENFORCE` | Не | `false` | При `false` Content-Security-Policy само отчита нарушенията; сменя се на `true`, когато в логовете вече няма нарушения |
| `TELEGRAM_BOT_TOKEN` | Не | — | Токен на Telegram бота за известия при сигнали, грешки, отключване на администрацията, смяна на ключ и покани |
| `TELEGRAM_CHAT_ID` | Не | — | Идентификатор на чата в Telegram, в който пристигат известията |
| `DAILY_TOTALS` | Не | `true` | Анонимни обобщени данни за всеки ден (използвани функции, грешки, външни заявки, разход за AI), достъпни с `admin totals`; с `false` броенето спира |
| `SLOW_REQUEST_APP_MS` | Не | `1000` | HTTP заявка, която отнеме поне толкова милисекунди, се записва в лога; `0` изключва проверката |
| `SLOW_REQUEST_DB_MS` | Не | `500` | Същото за HTTP заявка, чиито SQL заявки отнемат общо поне толкова; `0` изключва проверката |
| `SLOW_REQUEST_AI_MS` | Не | `20000` | Замества `SLOW_REQUEST_APP_MS` при заявките, които чакат AI модел |
| `CF_ACCESS_TEAM_DOMAIN` | За `/admin` | — | Домейнът на екипа в Cloudflare Zero Trust (`<team>.cloudflareaccess.com`) |
| `CF_ACCESS_AUD` | За `/admin` | — | Идентификаторът Application Audience (AUD) на `/admin` в Cloudflare Access |

Настройките, които зависят от домейна и прокси сървъра, са в `docker/docker-compose.yml`:

- `AllowedHosts`: разрешените имена на хостове, разделени с точка и запетая (`plate.peychev.uk;localhost`).
- `Passkeys__ServerDomain`: домейнът, за който важат ключовете за достъп по стандарта WebAuthn (`plate.peychev.uk`). Ако се смени, съществуващите ключове спират да работят.
- `ReverseProxy__KnownProxies`: IP адресът на доверения обратен прокси сървър (`172.30.0.10` за `cloudflared` в мрежата `tunnel`). Само от него се приемат `CF-Connecting-IP` и `X-Forwarded-Proto`, от които зависят ограниченията на заявките и защитените бисквитки.
- `Seed__DishesPath`: път в контейнера (`/data/bg-dishes.csv`) до незадължителния непубличен файл с ястия от външни източници (вж. [Данни за храните](#данни-за-храните)).

---

## Внедряване на wizard

В продукция приложението е в `~/docker/plate` на домашния сървър „wizard“ с Ubuntu и се отваря на `https://plate.peychev.uk` през Cloudflare Tunnel. Постоянните данни са в обикновени папки до кода (`~/docker/plate/db`, `~/docker/plate/keys` и `~/docker/plate/data`), свързани с контейнерите чрез bind mount, а не в именувани Docker томове. Така влизат изцяло в нощното резервно копие на сървъра.

### Първо пускане

Хранилището се копира от Mac. Филтрите `P` пазят данните на сървъра от `--delete` (само филтър по `.gitignore` не пречи на `rsync --delete` да изтрие `keys/` или `db/`):

```sh
rsync -av --delete --filter='P /db/' --filter='P /keys/' --filter='P /data/' --filter='P /docker/.env' \
    --filter=':- .gitignore' --exclude .git ~/Projects/services/plate/ wizard:docker/plate/
```

Ако се поддържа и непубличният файл с ястия (`data/bg-dishes.csv`), той се копира веднъж със `scp` в `~/docker/plate/data/`.

На wizard:

```sh
cd ~/docker/plate
mkdir -p keys data                           # преди първия старт, за да са собственост на uid 1000
cp docker/.env.example docker/.env           # попълват се POSTGRES_PASSWORD и желаните допълнителни настройки
openssl rand -base64 32 | tr -d '/+='        # генерира POSTGRES_PASSWORD
docker compose -f docker/docker-compose.yml up -d
```

Образът може и да се изгради направо на wizard, вместо да се изтегли от GHCR: задава се `APP_VERSION=<sha>`, добавя се `-f docker/docker-compose.build.yml --build`, а накрая се изпълнява `docker builder prune -f`, за да не заема кешът на SDK място на системния SSD.

Достъпът до папката с ключовете на Data Protection трябва да се ограничи, защото с тях могат да се подпишат бисквитки за вход и да се дешифрира записаният ключ за OpenRouter:

```sh
sudo chown -R 1000:1000 ~/docker/plate/keys
sudo chmod 700 ~/docker/plate/keys
```

Местата, на които отиват нощните резервни копия, също не бива да са достъпни за други, защото копията съдържат и `keys/`.

Контейнерът `app` се включва във външната мрежа `tunnel`, не отваря порт на сървъра, работи като `1000:1000` с коренова файлова система само за четене, с `/tmp` в паметта (`tmpfs`), без Linux capabilities и с `no-new-privileges`.

### Cloudflare

В таблото на Cloudflare Zero Trust към тунела `wizard` се добавя публичен адрес (public hostname):

- `plate.peychev.uk` → `http://plate-app:8080`

Cloudflare Access не бива да се поставя пред целия домейн: когато сесията му изтече, заявките на htmx и на офлайн опашката се провалят (вж. [SPEC.md](SPEC.md), раздел 9). Защитава се само `/admin` (вж. [Достъп до администрацията](#достъп-до-администрацията)).

До 9 ноември 2026 г. приложението беше на `gym.peychev.uk`. За стария адрес се оставят DNS запис през прокси сървъра на Cloudflare и правило за пренасочване (Redirect Rule), което препраща всяка заявка към `https://plate.peychev.uk` със същия път и параметри. Ключовете за достъп от стария домейн не важат на новия: потребителите влизат веднъж с паролата си и добавят нов ключ.

В настройките на зоната за `plate.peychev.uk` в Cloudflare:

- **Speed → Optimization:** Rocket Loader се изключва.
- **Scrape Shield:** Email Address Obfuscation се изключва.
- **Web Analytics:** автоматичното вмъкване на скрипт се изключва (CSP и без това блокира всеки вмъкнат скрипт).
- **Caching → Configuration:** Browser Cache TTL се задава на „Respect Existing Headers“.

След първото внедряване се проверява дали адресът стига до приложението:

```sh
curl -s -o /dev/null -w "%{http_code}\n" https://plate.peychev.uk/account/login
```

Отговорът трябва да е `200`. При `400` тунелът подава `Host`, който не е включен в `AllowedHosts`.

### Content Security Policy

В началото CSP е в режим само за отчитане (`CSP_ENFORCE=false`), а нарушенията пристигат на `/csp-report` и се записват в лога:

```sh
docker logs plate-app 2>&1 | grep "CSP violation"
```

Когато няколко дни обичайна употреба на истински телефони минат без нарушения, в `docker/.env` се задава `CSP_ENFORCE=true` и приложението се пуска отново:

```sh
docker compose -f docker/docker-compose.yml up -d
```

### Резервни копия

В `/usr/local/bin/homeserver-backup` се правят две промени (със `sudo`):

1. След дъмпа на Nextcloud се добавя дъмп на PostgreSQL във формата `custom` на `pg_dump` и проверка дали архивът се чете:

```bash
# Базата на Plate
docker exec plate-db sh -c 'pg_dump -Fc -U "$POSTGRES_USER" "$POSTGRES_DB"' \
    > "$SNAP/plate-db.dump.tmp" || fail "Plate database dump failed"
docker exec -i plate-db pg_restore --list < "$SNAP/plate-db.dump.tmp" > /dev/null \
    || fail "Plate database dump is unreadable"
mv "$SNAP/plate-db.dump.tmp" "$SNAP/plate-db.dump"
```

2. В командата `rsync`, до `--exclude=nextcloud/db_data/`, се добавя `--exclude=plate/db/`. Ако файловете на PostgreSQL се копират, докато базата работи, копието може да е неизползваемо; дъмпът няма този проблем. `keys/`, `data/` и `docker/.env` остават в копието на `rsync`, така че след възстановяване сесиите и записаните настройки се запазват.

### Възстановяване от резервно копие

```sh
cd ~/docker/plate
docker compose -f docker/docker-compose.yml stop app
docker exec plate-db sh -c 'dropdb -U "$POSTGRES_USER" "$POSTGRES_DB" && createdb -U "$POSTGRES_USER" "$POSTGRES_DB"'
docker run --rm --log-driver none -v /mnt/storage:/mnt/storage:ro alpine cat /mnt/storage/backups/latest/plate-db.dump \
    | docker exec -i plate-db sh -c 'pg_restore -U "$POSTGRES_USER" -d "$POSTGRES_DB" --no-owner'
docker compose -f docker/docker-compose.yml start app
```

### Пробно възстановяване

[tools/restore-drill.sh](tools/restore-drill.sh) проверява резервните копия, без да засяга работещата база: във временен контейнер `postgres:18` и в Docker мрежа без достъп навън.

```sh
cd ~/docker/plate
tools/restore-drill.sh                 # нов pg_dump от работещата база; схемата и броят редове трябва да съвпаднат точно
tools/restore-drill.sh nightly         # последният нощен дъмп; проверява се съвместимостта на таблиците и колоните
tools/restore-drill.sh nightly --app   # пуска и plate-app с ключовете от копието и проверява влизането
```

С `--app` скриптът копира ключовете на Data Protection от същото нощно копие и пуска наличния образ `plate-app:latest` в изолираната мрежа, без тайните от `.env` (т.е. без Telegram и OpenRouter). После влиза с временен потребител и проверява дали възстановеното приложение приема antiforgery бисквитка и токен, издадени от работещото приложение на `https://plate.peychev.uk`. Така се доказва, че ключовете от копието дешифрират бисквитките на текущите сесии, без да се създава нов ключ. Накрая всички временни контейнери, мрежи и файлове се изтриват.

### Обновяване

**Основен начин (автоматично, с GitHub Actions):** Качването в `main` пуска [.github/workflows/ci.yml](.github/workflows/ci.yml). Той изпълнява всички тестове и бързия тест на образа, публикува `ghcr.io/antoanbg3/plate:main` и `ghcr.io/antoanbg3/plate:sha-<7 знака>` и внедрява през собствения runner на `wizard`: прави `pg_dump` и го проверява, запазва предишния образ за връщане назад, пуска новия и следи `data-version` на `https://plate.peychev.uk/account/login`. При проблем автоматично връща предишната версия, а накрая чисти старите дъмпове. За връщане към по-стар образ работният процес се пуска ръчно с `workflow_dispatch` и `image_tag` (например `sha-abc1234`).

Хранилището е публично, а runner-ът е на домашния сървър, затова две неща не допускат чужд код до него. GitHub задържа всяко изпълнение, пуснато от външен участник, докато не бъде одобрено. Самият runner приема само задачи от качване в `main` и от ръчно или планирано изпълнение на `main`, а всички останали отказва: `ACTIONS_RUNNER_HOOK_JOB_STARTED` в `~/actions-runner/plate/.env` посочва скрипта, който проверява това преди началото на задачата. Ако runner-ът се регистрира наново, и двете се настройват отново. Логовете от изпълненията също са публични, затова при внедряване логът на приложението никога не се показва в тях.

**Резервен начин (направо от Mac):** Когато GitHub Actions или GHCR не работят, се внедрява от клона `main` без незаписани в Git промени. Прави го `tools/deploy.sh`, който изгражда образа на wizard с `docker-compose.yml` + `docker-compose.build.yml`:

```sh
tools/deploy.sh --dry-run   # показва какво би променил rsync, без да променя нищо на wizard
tools/deploy.sh             # проверка на CI, локални проверки, дъмп на базата, копиране, изграждане, изчакване на новата версия
tools/deploy.sh --skip-ci   # без проверка на CI в GitHub (например при срив на GitHub)
```

Какво прави `tools/deploy.sh`:

1. Проверява в GitHub Actions (с `gh`) как е минал `ci.yml` за точно този комит. Ако изпълнението е неуспешно или отменено, внедряването спира; ако още върви, скриптът го изчаква, след като приключат локалните проверки.
2. Изпълнява всички локални проверки с `bash tools/check.sh`.
3. Записва дъмп на работещата база в `~/plate-pre-<commit>-<time>.dump` на wizard и го проверява с `pg_restore --list`.
4. Копира кода, изгражда образа с `APP_VERSION=<short-sha>` чрез `docker-compose.yml` + `docker-compose.build.yml`, изчиства кеша от изграждането и следи `https://plate.peychev.uk/account/login`, докато `data-version` съвпадне с новия комит.
5. Изпълнява [tools/prune-predeploy-dumps.sh](tools/prune-predeploy-dumps.sh) `--apply` на wizard: остават най-новите 5 дъмпа отпреди внедряване и всички от последните 30 дни, а по-старите се местят в `~/predeploy-dumps-archive` (автоматично никога не се трият).

Архивът с дъмпове се преглежда и чисти на ръка:

```sh
ssh wizard 'ls -la ~/predeploy-dumps-archive'
ssh wizard 'rm ~/predeploy-dumps-archive/*.dump'
```

Миграциите се прилагат сами при стартиране. Изтритите храни, серии и упражнения се пазят 24 часа заради „Отмени“, а след това се премахват окончателно при почистването на всеки час. Ако миграцията `AddSoftDelete` се отмени, наскоро изтритите редове ще се появят отново. Затова тя не се отменя, а се възстановява дъмпът отпреди внедряването.

За да се измери колко време приложението не отговаря при внедряване, докато върви `tools/deploy.sh`, във втори терминал се пуска следната команда (вж. [docs/plans/2026-11-05-performance-plan.md](docs/plans/2026-11-05-performance-plan.md)):

```sh
node tools/perf/deploy-probe.mjs --out /private/tmp/deploy-probe.json --ssh wizard
```

### Внедряване извън домашната мрежа

Извън домашната мрежа `ssh wizard` минава през Cloudflare Tunnel. В `~/.ssh/config`, над `Host wizard`, се добавя блок `Match` (нужни са `brew install cloudflared` и SSH адрес на тунела `wizard`, защитен с приложение от тип self-hosted в Cloudflare Access):

```sshconfig
Match host wizard exec "! /usr/bin/nc -z -G 2 <LAN адресът на wizard> 22 >/dev/null 2>&1"
    HostName <SSH адресът на тунела>
    HostKeyAlias <LAN адресът на wizard>
    ProxyCommand /opt/homebrew/bin/cloudflared access ssh --hostname %h
```

При първото свързване, както и всеки път, когато сесията на Access изтече, се отваря браузър за вход в Cloudflare Access. Самото влизане по SSH остава с ключ.

### Обновяване на базовите образи

[docker/Dockerfile](docker/Dockerfile) фиксира двата образа на .NET по техния SHA-256 (digest), за да дава изграждането винаги един и същ резултат. Dependabot ([.github/dependabot.yml](.github/dependabot.yml)) отваря всеки месец заявки за сливане с новите версии на Docker образите, NuGet пакетите и GitHub Actions. Текущите стойности могат да се проверят и ръчно:

```sh
docker buildx imagetools inspect mcr.microsoft.com/dotnet/sdk:10.0 --format '{{json .Manifest.Digest}}'
docker buildx imagetools inspect mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra --format '{{json .Manifest.Digest}}'
```

За PostgreSQL се ползва общият таг `postgres:18`, така че нощният `~/bin/container-update` на wizard изтегля корекциите в рамките на версия 18.

### Ограничения на паметта

И двата контейнера започват с `mem_limit: 256m`, а `plate-app` работи с `cpus: "1.0"` и с workstation GC без паралелно събиране (само един heap, което спестява около 200 MB спрямо server GC при 4 ядра). Режимът на GC се вижда с `docker logs plate-app | grep "GC:"`, най-високото потребление се следи в Beszel, а `mem_limit` в `docker/docker-compose.yml` се задава на около два пъти повече от него. `cpu_shares: 8192` дава на двата контейнера предимство за процесора пред контейнерите за тестове и изграждане на същия сървър, а с `mem_reservation` (192 MB за приложението, 64 MB за базата) тази част от паметта им не се прехвърля в swap. Това важи само докато сборът от резервираната памет на всички контейнери е под 512 MB, колкото е `MemoryLow` на `system.slice` на wizard.

### Проверка на сървъра и дисковете

Периодично на wizard се проверяват SMART данните на дисковете и резервните копия (`sda` е системният SSD с `~/docker/plate/db` и `keys`, а `sdb` е твърдият диск за резервни копия, монтиран в `/mnt/storage`):

```sh
sudo smartctl -H -A /dev/sda
sudo smartctl -H -A /dev/sdb
sudo smartctl -l error /dev/sda
sudo tail -5 /mnt/storage/backups/backup.log
```

На компютъра за резервни копия датата на последния изтеглен архив трябва да съвпада с тази от `ssh wizard ~/bin/export-latest-backup name`, а в архива трябва да има дъмп на базата (`tar -tzf <archive> | grep plate-db.dump`).

---

## Администрация, AI и команден ред

### Потребители и покани

Публичната регистрация е изключена и Plate никога не изпраща имейли. Акаунт се създава с еднократна покана (от **Администрация → Invites** или от командния ред) или направо с `create-user`:

```sh
ssh wizard docker exec plate-app dotnet Plate.Web.dll invite create --note "Иван от залата" --expires 7d
ssh wizard docker exec plate-app dotnet Plate.Web.dll invite list --all
ssh wizard docker exec plate-app dotnet Plate.Web.dll invite revoke <id>
```

Линкът на поканата (`https://plate.peychev.uk/join/<token>`) се показва само веднъж, защото в базата се пази единствено негов SHA-256 хеш. Поканата важи от 1 до 30 дни (7 по подразбиране), а неизползваните покани могат да са най-много 5 наведнъж. Всяко използване се записва в одитния журнал, а при настроен Telegram се изпраща и известие.

Управление на акаунтите през SSH:

```sh
ssh -t wizard docker exec -it plate-app dotnet Plate.Web.dll create-user --email alex@example.com --name "Alex"
ssh -t wizard docker exec -it plate-app dotnet Plate.Web.dll reset-password --email alex@example.com
ssh -t wizard docker exec -it plate-app dotnet Plate.Web.dll delete-user --email alex@example.com
```

- Паролите са от поне 12 знака. Пет грешни опита заключват акаунта за 15 минути, а опитите за вход са ограничени и по IP адрес (10 за 5 минути), и общо (30 за 15 минути). Неуспешните опити са в лога като `Failed sign-in`.
- `reset-password` (през SSH; единственият начин за акаунти с роля `Dev`) и еднократните линкове за нова парола от **Администрация → Users**, които важат 24 часа (за акаунти без роля `Dev`), отключват акаунта и подновяват неговия security stamp, което прекратява всички сесии. Добавените ключове за достъп продължават да работят. На страницата от линка се вижда имейлът на акаунта, така че и човек, забравил с кой имейл влиза, може да си върне достъпа, без приложението да изпраща поща.
- `delete-user` иска имейлът да се въведе още веднъж (или приема `--yes`), отказва да премахне последния акаунт с роля `Dev`, изтрива всички данни на потребителя и оставя споделените храни и одитния журнал.
- При първото влизане се отваря `/welcome` с чата за настройка (или с обикновен формуляр, ако AI чатът е изключен). По-късно той може да се пусне отново от **Настройки**.
- Ключове за достъп с Face ID / Touch ID се добавят в **Настройки → Вход и сигурност**.

### Достъп до администрацията

В уеб администрацията на `/admin` (**Настройки → Администрация**) се преглеждат обратната връзка, разчетените храни, групираните грешки и сканираните етикети, пишат се новините за „Какво ново“, управляват се ключът, моделите и усилието на AI и се пускат оценки на моделите. Оттам се отварят и поканите, списъкът с потребители (с ролята на треньор и с еднократни линкове за нова парола за акаунтите без роля `Dev`) и одитният журнал. Страниците на администрацията са само на английски. Акаунтите без роля `Dev` получават `404`.

За достъп са нужни и трите нива:

1. **Роля `Dev`** (само от командния ред):

```sh
ssh wizard docker exec plate-app dotnet Plate.Web.dll role grant dev --email you@example.com
ssh wizard docker exec plate-app dotnet Plate.Web.dll role list
```

   При активна сесия ролята се прилага в рамките на 5 минути, а при ново влизане действа веднага. `role revoke dev` спира достъпа веднага.

2. **Cloudflare Access за `/admin`:** В Zero Trust се създава приложение от тип self-hosted за адреса `plate.peychev.uk` и пътя `admin`, със сесия от 24 часа, което допуска само имейла на администратора, с еднократен код (One-time PIN). Домейнът на екипа и идентификаторът Application Audience (AUD) се добавят в `~/docker/plate/docker/.env`:

```sh
CF_ACCESS_TEAM_DOMAIN=<team>.cloudflareaccess.com
CF_ACCESS_AUD=<aud-tag>
```

   Приложението се пуска отново с `docker compose -f docker/docker-compose.yml up -d`. Plate сам проверява `Cf-Access-Jwt-Assertion` и в продукция държи `/admin` изключен, докато не бъдат зададени и двете променливи. Накрая се проверява дали `curl -sI https://plate.peychev.uk/admin` препраща към Cloudflare Access.

3. **Отключване с ключ за достъп:** `/admin/unlock` иска потвърждение с Face ID / Touch ID чрез някой от ключовете за достъп на акаунта. Отключването изтича след 30 минути без действие (най-късно след 4 часа), изпраща известие в Telegram и приключва с бутона Lock now, при изход или при смяна на паролата. Ако на iOS след входа в Cloudflare Access приложението от началния екран не се отвори отново, `https://plate.peychev.uk/admin` се отваря в Safari.

### AI модели, снимки на етикети и гласово въвеждане

Ключът за [OpenRouter](https://openrouter.ai/keys) се записва в `/admin/ai` (пази се шифрован с Data Protection и е общ за всички акаунти) или се задава като `OPENROUTER_API_KEY` в `docker/.env`. Всяка AI задача има собствен модел, а за чат задачите се задава и нивото на усилие при разсъждаване:

- **Разчитане на храна (`parser`):** Извлича от текста храните, количествата и начина на приготвяне (по подразбиране `openai/gpt-6-luna` или `OPENROUTER_MODEL`). Използва се и за съкращаване на имената на намерените храни.
- **Избор на храна (`matcher`):** По подразбиране е `off` и храните се класират с детерминистичен алгоритъм в базата. Вместо него модел от OpenRouter, предназначен за избор между варианти (decision model), може да избира сред най-близките храни от базата (`docker logs plate-app | grep "Jev "`).
- **Оценка на храна (`estimator`):** Оценява стойностите на 100 г за храните без съвпадение, като се опира на най-близките редове в базата (по подразбиране е моделът за разчитане; с `off` остават неговите собствени предположения; `docker logs plate-app | grep "Food estimator"`).
- **Чат за настройка (`onboarding`) и седмично обобщение (`weekly`):** Чат модели за `/welcome` и за обобщението в понеделник на екрана „Днес“ (по подразбиране е моделът за разчитане; с `off` вместо чата остава обикновеният формуляр, а обобщенията спират).
- **Четене на етикети (`label`):** Модел за разпознаване на изображения, който попълва ръчния формуляр за храна по най-много три снимки на етикета (по подразбиране `google/gemini-3.5-flash-lite`; с `off` функцията се скрива). От етикет със стойности на 100 мл се създава храна, която се мери в милилитри. Снимките се пазят 30 дни (виждат се в **Администрация → Labels** или с `feedback labels --edited`), а данните за сканирането се пазят 180 дни. Примерната снимка за теста се генерира отново с `tools/labels/make-sample.sh`.
- **Гласово въвеждане (`transcriber`):** Моделът за разпознаване на реч зад микрофона в раздел „Текст“. По подразбиране е `off` и микрофонът не се вижда. Включва се с `ai set-model transcriber microsoft/mai-transcribe-2.5` (0.10 долара на час аудио); ако проверката след включването не мине, настройката се връща ръчно на `off`. Браузърът изпраща до една минута моно WAV на 16 kHz, а записите никога не се пазят. При избора на модел се виждат всички модели за разпознаване на реч в OpenRouter с цената им на минута аудио (или на милион токени); трябва да се избере такъв, който поддържа български.

Настройките на AI се управляват и от командния ред, откъдето се вижда и одитният журнал:

```sh
ssh wizard docker exec plate-app dotnet Plate.Web.dll ai show
ssh -t wizard docker exec -it plate-app dotnet Plate.Web.dll ai set-key
ssh wizard docker exec plate-app dotnet Plate.Web.dll ai set-model matcher off
ssh wizard docker exec plate-app dotnet Plate.Web.dll ai set-model label google/gemini-3.5-flash-lite
ssh wizard docker exec plate-app dotnet Plate.Web.dll ai set-effort parser low
ssh wizard docker exec plate-app dotnet Plate.Web.dll ai test
ssh wizard docker exec plate-app dotnet Plate.Web.dll ai test label
ssh wizard docker exec plate-app dotnet Plate.Web.dll ai test transcriber
ssh wizard docker exec plate-app dotnet Plate.Web.dll admin audit --since 30d
```

`ai set-key` чете ключа от стандартния вход, а не като аргумент, за да не остане в историята на терминала и в списъка с процеси.

### Обратна връзка

Потребителите изпращат сигнали и екранни снимки от **Настройки → Изпрати обратна връзка**, оценяват разчитането на храната в **Провери храните** и могат да съобщят за проблем направо при резултат от баркод, предложение за прогресия, оценка на поддържащите калории или храна, оценена от AI. Необработените грешки на сървъра и в браузъра се записват автоматично.

```sh
ssh wizard docker exec plate-app dotnet Plate.Web.dll feedback digest
ssh wizard docker exec plate-app dotnet Plate.Web.dll feedback show 12
ssh wizard docker exec plate-app dotnet Plate.Web.dll feedback status 12 fixed --reply "Поправено е, благодаря." --version abc1234
```

Целият процес по обработка на сигналите е описан в [docs/feedback-triage.md](docs/feedback-triage.md). Когато са зададени `TELEGRAM_BOT_TOKEN` и `TELEGRAM_CHAT_ID`, за всеки нов сигнал и всяка нова грешка пристига кратко известие в Telegram (само номер, име на подателя, вид, област и първите 80 знака).

### Команди

Всички команди се изпълняват с `dotnet Plate.Web.dll <command>` (локално: `dotnet run --project src/Plate.Web -- <command>`; на wizard: `ssh wizard docker exec plate-app dotnet Plate.Web.dll <command>`). Логовете им отиват в stderr, така че stdout може да се подаде на друга програма.

| Команда | Какво прави |
|---|---|
| `create-user --email <email> --name <name>` | Създава акаунт (паролата се въвежда или се чете от стандартния вход) |
| `reset-password --email <email>` | Задава нова парола, отключва акаунта и прекратява сесиите му |
| `delete-user --email <email> [--yes]` | Изтрива завинаги акаунт с всичките му данни |
| `invite create\|list\|revoke` | Създава (`--note`, `--expires 7d`), показва (`--all`) или отменя еднократни покани |
| `role grant\|revoke dev\|trainer --email <email>` / `role list` | Дава и отнема ролите `Dev` (администратор) и `Trainer` (треньор) и показва кой ги има |
| `ai show\|set-model\|set-effort\|set-key\|clear-key\|test [label\|transcriber]` | Показва, настройва и проверява ключа за OpenRouter, моделите и усилието им |
| `admin audit [--since 30d] [--json]` | Показва одитния журнал на администрацията |
| `admin totals [--days 30] [--json]` | Показва анонимните обобщени данни по дни |
| `feedback digest\|list\|show\|attachment\|status` | Показва сигналите и екранните снимки и изпраща отговор на потребителите |
| `feedback parses\|eval\|parsebench\|matchbench\|pilot` | Показва разчетените храни, пуска повторни оценки и сравнителни тестове на разчитането и избора на храна |
| `feedback labels\|label\|label-photo` | Показва сканираните етикети и извлича запазените снимки |
| `feedback errors` | Показва групирано записаните грешки на сървъра и в браузъра |
| `feedback changelog add\|list\|remove` | Управлява новините „Какво ново“, които се показват на екрана „Днес“ |

Всяка команда в `plate-app` пуска втори .NET процес, който дели същите 256 MB памет. Ако `docker stats plate-app` показва, че паметта е почти запълнена, командата се изпълнява в отделен временен контейнер:

```sh
ssh wizard "cd ~/docker/plate && docker compose -f docker/docker-compose.yml run --rm --no-deps app feedback digest"
```

---

## Данни за храните, езици и облик

### Данни за храните

При стартиране Plate зарежда своите 93 упражнения и източниците с храни. Зареждането може да се повтаря безопасно: добавят се само липсващите редове, а новите колони се попълват и в съществуваща база.

- **USDA FoodData Central (CC0):** `src/Plate.Web/Data/Seed/usda-foods.csv` (около 8000 храни без марка). Файлът се генерира наново с `python3 tools/usda/build_usda_subset.py`, който накрая изброява храните, на които правилото `ZERO_FIBER` е задало 0 фибри. Българските имена (`name_bg`) се обновяват с `node tools/foods/translate-usda.mjs`.
- **Продукти от Open Food Facts и подбрани на ръка храни:** `src/Plate.Web/Data/Seed/bg-foods.csv` съдържа около 3440 продукта от [Open Food Facts](https://world.openfoodfacts.org) (ODbL), които се продават в България, и подбрани храни без марка от `tools/foods/lidl-bakery.csv` (източниците и методът са в [tools/foods/lidl-bakery.md](tools/foods/lidl-bakery.md)) и `tools/foods/mixed-drinks.csv`. `tests/js/curated-foods.test.cjs` следи подбраните редове никога да не отпаднат.
- **Български ястия (по желание, само локално):** Ястията, събрани от български таблици с калории и от уеб страници, принадлежат на сайтовете, от които са взети. Затова не влизат в хранилището, а стоят в `data/bg-dishes.csv`, който Git игнорира. `docker-compose.yml` монтира `~/docker/plate/data` като `/data` с `Seed__DishesPath=/data/bg-dishes.csv` (`appsettings.Development.json` сочи към `../../data/bg-dishes.csv`). Без този файл Plate работи нормално с USDA и `bg-foods.csv`, както е в CI и в тестовете.
- **Корекции при стартиране:** От `src/Plate.Web/Data/Seed/` се прилагат и `piece-weights.csv` (обичайното тегло на една бройка), `reference-fixes.csv` (поправени макроси, проверени с `tools/foods/audit-reference.mjs`), `retired-products.csv` (премахва подвеждащи записи от Open Food Facts) и `reference-fiber.csv` (фибри за българските храни без марка, за които таблиците не дават стойност: 0 за обикновено месо, риба и млечни продукти и истинските стойности за хуск и инулин). След това в запазените рецепти се допълват фибрите и наситените мазнини, които преди са липсвали за съставките им.
- **Всекидневни думи:** `src/Plate.Web/Data/Seed/everyday-foods.csv` определя коя споделена храна се има предвид с една-единствена дума („хляб“, „sugar“, „наденица“) и кои думи са твърде общи („салата“, „soup“). Файлът е направен да се чете и редактира на ръка: по една храна на ред, с думите на двата езика, разделени с `|`, и с името на храната (`usda:` или `reference:`). Кога се прилага, е описано в [SPEC.md](SPEC.md), раздел 6.1, а `EverydayFoodsTableTests` проверява дали всяко име от USDA съществува и дали никоя дума не се повтаря.

Българските храни се обновяват със следните команди (нужни са програмата `firecrawl` и ключ за OpenRouter в `OPENROUTER_API_KEY` или `~/.config/plate/openrouter-key`; с `OPENROUTER_MODEL` се сменя моделът):

```sh
node tools/foods/collect-tables.mjs     # след изтеглянето на двете таблици (вж. началото на файла)
node tools/foods/collect-dishes.mjs     # по едно търсене с firecrawl за всеки ред от tools/foods/dishes.txt
node tools/foods/collect-off.mjs        # през API за търсене на Open Food Facts, по една страница в секунда
node tools/foods/merge.mjs              # маха повторенията спрямо USDA; записва bg-foods.csv и data/bg-dishes.csv
node tools/foods/add-fiber.mjs          # попълва фибри и наситени мазнини на продуктите по баркод
```

Домашно приготвените ястия е най-добре да се записват като лични рецепти (**Храна → Скорошни → Рецепти → Нова рецепта**). Тогава стойностите на 100 г (и фибрите, ако ги има за съставките) се изчисляват точно, по съставките и теглото след готвене.

### Език и тема

Всеки потребител избира езика (български или английски) и темата (тъмна, светла или системна) в **Настройки → Общи**. Всички текстове в интерфейса минават през `L["..."]` в изгледите, `LocalText` в C# и `t("...")` в скриптовете, а българският превод е в `src/Plate.Web/Resources/strings.bg.json`. `CatalogueTests` и `BulgarianCatalogueTests` се провалят, ако някой превод липсва, е излишен или не спазва правилата.

Новите текстове се извличат, а черновата на българския им превод се прави така:

```sh
GYM_WRITE_KEYS=1 dotnet test tests/Plate.Web.Tests --filter CatalogueTests
node tools/i18n/translate.mjs    # превежда липсващите текстове през OpenRouter; преди комит се преглеждат
```

Цветовете, размерите и отстоянията са в `src/Plate.Web/wwwroot/css/tokens.css`, стиловете на елементите са в `src/Plate.Web/wwwroot/css/app.css`, а общите анимации са в `src/Plate.Web/wwwroot/js/motion.js`.

### Икона на приложението

Изходният файл на иконата е `tools/icons/icon.svg` (и `tools/icons/favicon.svg` за малките размери). След промяна PNG файловете се генерират отново и се вдига номерът в `CACHE` в `src/Plate.Web/wwwroot/sw.js`:

```sh
cd tools/icons && swift render.swift ../../src/Plate.Web/wwwroot/icons
```

---

## Инсталиране на iPhone

1. `https://plate.peychev.uk` се отваря в Safari и се влиза в акаунта.
2. Избира се **Споделяне** (на iOS 26 е под `⋯` до адреса), после **Добавяне към началния екран** → **Добавяне**.
3. Plate се отваря от новата икона. Входът важи 30 дни и се подновява при употреба. iOS пази данните на приложенията от началния екран отделно от Safari, затова след инсталирането може да се наложи още едно влизане.

**Настройки → Добавяне към началния екран** показва указания и за Safari, и за другите браузъри на iOS, за Android и за компютър.

### Изтегляне на данните и работа без връзка

- **Изтегляне:** **Настройки → Експортирай всички данни** сваля ZIP с CSV файлове, които се отварят с Excel или Numbers. В тях са тренировките, сериите, бележките и теглото на лоста по упражнения, измерванията на теглото, дневникът на храненето, личните храни, запазените ястия, рецептите, историята на хранителните цели, идентификаторите на приетите формуляри за храна, обичайните храни, разчетените текстове, незавършеният чат за настройка, сигналите, сканираните етикети (без снимките), записите за AI заявките и настройките на профила.
- **Работа без връзка:** Чакащите серии и сигнали се пазят отделно за всеки акаунт в `localStorage` (а когато не може да се използва, само в паметта, с предупреждение). Изпращат се автоматично при възстановяване на връзката, при връщане в приложението и на всеки 15 секунди. При приключване на тренировка първо се изпращат чакащите ѝ серии. Всеки формуляр за храна съдържа еднократен идентификатор, така че повторен опит след прекъсната връзка не записва храната два пъти, а екранът „Провери храните“ може да се презареди или да се отвори пак без нова заявка към езиковия модел.

---

## Документация

- [diploma/README.md](diploma/README.md): дипломният проект, със заданието, сроковете, липсващите функции и правилата за този клон
- [SPEC.md](SPEC.md): пълната спецификация на продукта, моделът на данните, правилата за изчисленията, сигурността и етапите на разработка
- [AGENTS.md](AGENTS.md): правила на хранилището, команди и изисквания към кода
- [docs/feedback-triage.md](docs/feedback-triage.md): как се обработват сигналите, грешките и оценките от работещото приложение
- [tools/matchbench/README.md](tools/matchbench/README.md): данни и офлайн проверка за избора на храна
- [tools/perf/README.md](tools/perf/README.md): инструменти за локално измерване на производителността и как се повтарят измерванията
- [tools/foods/lidl-bakery.md](tools/foods/lidl-bakery.md): източници и метод за оценка на подбраните печива от Lidl България
- [design-samples/README.md](design-samples/README.md): прототипи на дизайна и инструменти за екранни снимки

На български са този файл, `SPEC.md` и папка `diploma/`, останалите документи са на английски.

---

## Лицензи

Кодът, документацията и данните, събрани за този проект, са под лиценза MIT ([LICENSE](LICENSE)). Изключение са следните части, които запазват собствените си условия:

- `src/Plate.Web/Data/Seed/usda-foods.csv`: от USDA FoodData Central (обществено достояние, CC0). Добавените към него български имена са под [LICENSE](LICENSE).
- Редовете `product` в `src/Plate.Web/Data/Seed/bg-foods.csv`: от [Open Food Facts](https://world.openfoodfacts.org), © сътрудниците на Open Food Facts, под [Open Database License (ODbL 1.0)](https://opendatacommons.org/licenses/odbl/1-0/). Всяка база данни, производна от тях, остава под ODbL.
- Редовете `generic` в `src/Plate.Web/Data/Seed/bg-foods.csv` (от `tools/foods/lidl-bakery.csv` и `tools/foods/mixed-drinks.csv`): събрани за този проект и под [LICENSE](LICENSE). Ястията, събрани от външни български таблици, не се разпространяват с това хранилище.
- Включените библиотеки за потребителския интерфейс в `src/Plate.Web/wwwroot/lib` (всяка с лицензния си файл в същата папка): htmx (Zero-Clause BSD), Chart.js (MIT), `barcode-detector` и `zxing-wasm` (MIT) и шрифтът Fira Sans (SIL Open Font License 1.1).
