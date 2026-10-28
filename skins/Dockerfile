# Skin-picker website (PHP + PDO MySQL). The site's files are mounted by docker-compose.yml.
FROM php:8.3-apache
# Production php.ini: the site has PHP warnings that would otherwise be printed on the page.
RUN docker-php-ext-install pdo_mysql \
 && mv "$PHP_INI_DIR/php.ini-production" "$PHP_INI_DIR/php.ini"
