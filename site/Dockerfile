# Built from the repository root: docker build -f site/Dockerfile .
FROM node:26-alpine AS build
WORKDIR /repo/site

COPY site/package.json site/package-lock.json ./
RUN npm ci

# Pages import the feature list, changelog and data processing facts the app also uses.
COPY web/src/content/ ../web/src/content/
COPY site/ .
RUN npm run build

FROM nginx:alpine AS runtime
COPY --from=build /repo/site/dist /usr/share/nginx/html
COPY site/nginx/nginx.conf /etc/nginx/nginx.conf
COPY site/nginx/default.conf /etc/nginx/conf.d/default.conf
COPY site/nginx/negotiate.js /etc/nginx/njs/negotiate.js
COPY web/security-headers.conf /etc/nginx/security-headers.conf
EXPOSE 80
