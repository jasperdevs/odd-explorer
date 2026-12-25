# The logo

`logo.json` has its corners. Everything else is made from it with the tools of [OddSuite](https://github.com/jasperdevs/odd-suite/blob/main/design/logo.md):

```
python logo.py draw logo.json logo.svg --name OddExplorer
python logo.py check logo.svg --name OddExplorer
python logo.py build logo.svg out --name OddExplorer
python wordmark.py OddExplorer logo.svg wordmark.svg
```

`out` has the icons for `src/OddExplorer/Assets` and `site/public/assets/site`.
