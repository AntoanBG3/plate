# Licences and attribution

The code, documentation, and data compiled for this project are licensed under the MIT License ([LICENSE](../LICENSE)), with the following exceptions that retain their own terms:

- `src/Plate.Web/Data/Seed/usda-foods.csv`: sourced from USDA FoodData Central (public domain, CC0). The Bulgarian names added to it are covered by [LICENSE](../LICENSE).
- `product` rows in `src/Plate.Web/Data/Seed/bg-foods.csv`, the corrections to them in `product-name-fixes.csv` and `retired-products.csv`, and the rows of `portion-weights.csv` that cite it: sourced from [Open Food Facts](https://world.openfoodfacts.org), © Open Food Facts contributors, available under the [Open Database License (ODbL 1.0)](https://opendatacommons.org/licenses/odbl/1-0/). Any database derived from them remains under the ODbL. The app says so at the bottom of Settings, and `NOTICE.txt` beside the files goes into the Docker image with them.
- `generic` rows in `src/Plate.Web/Data/Seed/bg-foods.csv` (from `tools/foods/lidl-bakery.csv` and `tools/foods/mixed-drinks.csv`): this project's own compilation, covered by [LICENSE](../LICENSE). Dishes compiled from third-party Bulgarian tables are not distributed in this repository.
- Vendored front-end libraries in `src/Plate.Web/wwwroot/lib` (each with its licence file alongside it): htmx (Zero-Clause BSD), Chart.js (MIT), `barcode-detector` and `zxing-wasm` (MIT), and the Fira Sans font (SIL Open Font License 1.1).
