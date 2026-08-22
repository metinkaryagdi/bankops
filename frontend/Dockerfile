# syntax=docker/dockerfile:1
#
# BankOps frontend — Vite ile derlenip nginx ile servis edilir.
# nginx tercihinin gerekcesi frontend/nginx.conf basindadir.

# ---------------------------------------------------------------- 1) derleme
FROM node:22-alpine AS build
WORKDIR /app

# Once yalnizca manifest: kaynak degistiginde npm katmani onbellekten gelir.
COPY package.json package-lock.json ./

# `npm ci` — package-lock.json'a birebir uyar. `npm install` derleme sirasinda
# kilit dosyasini gunceleyebilir; imajin kaynak agaciyla ayni bagimliliklari
# kurdugundan emin olmak icin `ci` kullanilir.
RUN npm ci

COPY . .

# tsc -b + vite build: tip hatasi imaji da patlatir (build script'i ikisini birden kosar).
RUN npm run build

# ---------------------------------------------------------------- 2) servis
FROM nginx:1.27-alpine AS runtime

COPY --from=build /app/dist /usr/share/nginx/html
COPY nginx.conf /etc/nginx/conf.d/default.conf

EXPOSE 8080
