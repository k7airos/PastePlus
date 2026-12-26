# 只有一个静态程序，没有 shell，也不用 root 运行。
FROM golang:1.27-alpine AS build
WORKDIR /src
COPY go.mod go.sum ./
RUN go mod download
COPY *.go ./
# timetzdata：每日流量按 TZ 设的时区清零，镜像里没有系统自带的时区表。
RUN CGO_ENABLED=0 go build -trimpath -tags timetzdata -ldflags="-s -w" -o /out/pasteplus-relay . && mkdir /out/data

FROM scratch
COPY --from=build /out/pasteplus-relay /pasteplus-relay
# 申请证书时用来确认对方是谁。
COPY --from=build /etc/ssl/certs/ca-certificates.crt /etc/ssl/certs/
# 新建的数据卷沿用这个目录的主人，程序才写得进去。
COPY --from=build --chown=65532:65532 /out/data /data
USER 65532:65532
EXPOSE 8443
ENTRYPOINT ["/pasteplus-relay"]
